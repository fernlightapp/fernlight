// SPDX-License-Identifier: GPL-3.0-or-later
#include "recorder.h"
#include <gst/app/gstappsink.h>
#include <gst/app/gstappsrc.h>
#include <gst/video/video.h>
#include <algorithm>
#include <cmath>
#include <cstring>

namespace {
constexpr int kRate = 44100;
constexpr GstClockTime kStep = GST_MSECOND;  // the least time between two pictures

bool wait_for_end(GstElement *pipeline, GstClockTime timeout, std::string &error) {
    GstBus *bus = gst_element_get_bus(pipeline);
    GstMessage *m = gst_bus_timed_pop_filtered(bus, timeout, (GstMessageType)(GST_MESSAGE_EOS | GST_MESSAGE_ERROR));
    bool ok = m && GST_MESSAGE_TYPE(m) == GST_MESSAGE_EOS;
    if (!m) error = "it took too long";
    else if (!ok) {
        GError *err = nullptr;
        gst_message_parse_error(m, &err, nullptr);
        error = err->message;
        g_error_free(err);
    }
    if (m) gst_message_unref(m);
    gst_object_unref(bus);
    return ok;
}

GstElement *parse(const std::string &description, std::string &error) {
    GError *err = nullptr;
    GstElement *p = gst_parse_launch(description.c_str(), &err);
    if (!err) return p;
    error = err->message;
    g_error_free(err);
    if (p) gst_object_unref(p);
    return nullptr;
}

std::string encoder_input(int width, int height) {
    return "d3d11convert ! video/x-raw(memory:D3D11Memory),format=NV12,width=" + std::to_string(width) + ",height=" +
           std::to_string(height) + ",pixel-aspect-ratio=1/1 ! ";
}

// The first encoder that really works here at this size: being installed doesn't mean the graphics card has it.
// "known" is the one that worked before; it isn't tried again.
std::string choose_encoder(int width, int height, std::string &known) {
    std::string kbit = std::to_string(std::clamp((int)(width * (int64_t)height * 60 / 10000), 5000, 40000));
    const std::string high = " ! video/x-h264,profile=high";
    const std::string all[] = {
        "nvd3d11h264enc gop-size=120 bitrate=" + kbit + high,
        "amfh264enc gop-size=120 bitrate=" + kbit + high,
        "qsvh264enc gop-size=120 bitrate=" + kbit + high,
        "mfh264enc gop-size=120 bitrate=" + kbit,
        "d3d11download ! videoconvert ! openh264enc gop-size=120 complexity=low bitrate=" + kbit + "000",
    };
    for (auto &encoder : all) {
        std::string ignored, name = encoder.substr(0, encoder.find(" gop-size"));
        if (name == known) return encoder;
        if (!known.empty()) continue;
        GstElement *p = parse("videotestsrc num-buffers=5 ! video/x-raw,format=NV12,width=320,height=320 ! d3d11upload ! " +
                              encoder_input(width, height) + encoder + " ! h264parse ! fakesink", ignored);
        if (!p) continue;
        gst_element_set_state(p, GST_STATE_PLAYING);
        bool works = wait_for_end(p, 4 * GST_SECOND, ignored);
        gst_element_set_state(p, GST_STATE_NULL);
        gst_object_unref(p);
        if (works) {
            known = name;
            return encoder;
        }
    }
    return "";
}
}  // namespace

bool Recorder::start(const std::string &path, GstSample *first, GstContext *device, GstClock *clock, int fps, std::string &error) {
    GstVideoInfo info;
    GstCaps *shown = first ? gst_sample_get_caps(first) : nullptr;
    if (!shown || !gst_video_info_from_caps(&info, shown)) {
        error = "there is no picture yet";
        return false;
    }
    int width = info.width & ~1, height = info.height & ~1;
    std::string encode = choose_encoder(width, height, encoder);
    if (encode.empty()) {
        error = "this PC has no video encoder that works";
        return false;
    }
    GstElement *p = parse("appsrc name=video ! d3d11upload ! " + encoder_input(width, height) + encode + " ! h264parse ! "
        "queue max-size-buffers=0 max-size-bytes=0 max-size-time=0 ! mux. "
        "appsrc name=audio ! audioconvert ! avenc_aac bitrate=192000 ! aacparse ! "
        "queue max-size-buffers=0 max-size-bytes=0 max-size-time=0 ! mux. "
        // Playable even if the PC loses power halfway, and an ordinary file once it's finished.
        "mp4mux name=mux fragment-duration=1000 fragment-mode=first-moov-then-finalise ! filesink name=file", error);
    if (!p) return false;
    if (device) gst_element_set_context(p, device);
    GstElement *file = gst_bin_get_by_name(GST_BIN(p), "file");
    g_object_set(file, "location", path.c_str(), nullptr);
    gst_object_unref(file);
    GstElement *video = gst_bin_get_by_name(GST_BIN(p), "video"), *audio = gst_bin_get_by_name(GST_BIN(p), "audio");
    GstCaps *caps = gst_caps_copy(shown);
    gst_caps_set_simple(caps, "framerate", GST_TYPE_FRACTION, fps, 1, nullptr);
    // If the encoder can't keep up, skip pictures instead of holding on to the ones the decoder needs back.
    g_object_set(video, "caps", caps, "format", GST_FORMAT_TIME, "max-buffers", (guint64)4, "max-bytes", (guint64)0, "max-time", (guint64)0,
                 "leaky-type", GST_APP_LEAKY_TYPE_DOWNSTREAM, nullptr);
    gst_caps_unref(caps);
    caps = gst_caps_from_string("audio/x-raw,format=S16LE,layout=interleaved,rate=44100,channels=2");
    g_object_set(audio, "caps", caps, "format", GST_FORMAT_TIME, "max-bytes", (guint64)0, nullptr);
    gst_caps_unref(caps);
    if (gst_element_set_state(p, GST_STATE_PLAYING) == GST_STATE_CHANGE_FAILURE) {
        wait_for_end(p, 0, error);
        gst_element_set_state(p, GST_STATE_NULL);
        gst_object_unref(video);
        gst_object_unref(audio);
        gst_object_unref(p);
        return false;
    }
    std::lock_guard g(lock_);
    pipeline_ = p;
    video_ = video;
    audio_ = audio;
    clock_ = clock;
    start_ = gst_clock_get_time(clock);
    last_picture_ = 0;
    width_ = info.width;
    height_ = info.height;
    resized_ = false;
    sound_.clear();
    sound_from_ = sound_next_ = 0;
    push_picture(gst_sample_get_buffer(first), 0);
    return true;
}

void Recorder::push_picture(GstBuffer *buffer, GstClockTime time) {
    GstBuffer *b = gst_buffer_copy(buffer);  // shares the picture itself
    GST_BUFFER_PTS(b) = last_picture_ = time;
    GST_BUFFER_DTS(b) = GST_BUFFER_DURATION(b) = GST_CLOCK_TIME_NONE;
    gst_buffer_replace(&shown_, b);
    gst_app_src_push_buffer(GST_APP_SRC(video_), b);
}

void Recorder::video(GstBuffer *buffer, int width, int height, GstClockTime time) {
    std::lock_guard g(lock_);
    if (!pipeline_ || resized_) return;
    if (width != width_ || height != height_) {
        resized_ = true;
        return;
    }
    push_picture(buffer, std::max(time > start_ ? time - start_ : 0, last_picture_ + kStep));
}

void Recorder::audio(const float *samples, int frames, GstClockTime time) {
    std::lock_guard g(lock_);
    if (!pipeline_) return;
    int64_t at = llround(((double)time - (double)start_) * kRate / GST_SECOND);
    if (std::abs(at - sound_next_) < kRate / 20) at = sound_next_;  // only jitter: no gaps between neighbors
    if (at > sound_next_ + 10 * kRate) return;                      // nonsense
    sound_next_ = at + frames;
    int64_t skip = std::max<int64_t>(0, sound_from_ - at);          // from before the start, or too late
    if (skip >= frames) return;
    size_t end = (size_t)(at + frames - sound_from_) * 2;
    if (sound_.size() < end) sound_.resize(end);
    for (int64_t i = skip * 2; i < frames * 2; i++)
        sound_[(size_t)((at - sound_from_) * 2 + i)] = (int16_t)lrintf(std::clamp(samples[i], -1.0f, 1.0f) * 32767);
}

void Recorder::push_sound(int64_t until) {
    if (until <= sound_from_) return;
    size_t count = (size_t)(until - sound_from_) * 2;
    if (sound_.size() < count) sound_.resize(count);  // silence
    GstBuffer *b = gst_buffer_new_memdup(sound_.data(), count * 2);
    GST_BUFFER_PTS(b) = gst_util_uint64_scale(sound_from_, GST_SECOND, kRate);
    GST_BUFFER_DURATION(b) = gst_util_uint64_scale(until - sound_from_, GST_SECOND, kRate);
    sound_.erase(sound_.begin(), sound_.begin() + count);
    sound_from_ = until;
    gst_app_src_push_buffer(GST_APP_SRC(audio_), b);
}

void Recorder::keep_going(GstSample *current) {
    std::lock_guard g(lock_);
    if (!pipeline_) return;
    GstClockTime now = gst_clock_get_time(clock_) - start_;
    if (current && !resized_ && now > last_picture_ + 500 * GST_MSECOND) {
        GstVideoInfo info;
        if (gst_video_info_from_caps(&info, gst_sample_get_caps(current)) && info.width == width_ && info.height == height_)
            push_picture(gst_sample_get_buffer(current), now - 100 * GST_MSECOND);
    }
    if (now > GST_SECOND) push_sound(gst_util_uint64_scale(now - GST_SECOND, kRate, GST_SECOND));  // late sound may still come
}

bool Recorder::failed(std::string &error) {
    std::lock_guard g(lock_);
    if (!pipeline_) return false;
    GstBus *bus = gst_element_get_bus(pipeline_);
    GstMessage *m = gst_bus_pop_filtered(bus, GST_MESSAGE_ERROR);
    gst_object_unref(bus);
    if (!m) return false;
    GError *err = nullptr;
    gst_message_parse_error(m, &err, nullptr);
    error = err->message;
    g_error_free(err);
    gst_message_unref(m);
    return true;
}

void Recorder::finish(std::string &error) {
    GstElement *p, *video, *audio;
    {
        std::lock_guard g(lock_);
        if (!pipeline_) return;
        // Keeps the last picture up to the end. A file with a single picture would come out without any.
        if (shown_) push_picture(shown_, std::max(gst_clock_get_time(clock_) - start_, last_picture_ + 20 * GST_MSECOND));
        gst_buffer_replace(&shown_, nullptr);
        push_sound(gst_util_uint64_scale(std::max(gst_clock_get_time(clock_) - start_, last_picture_), kRate, GST_SECOND));
        gst_app_src_end_of_stream(GST_APP_SRC(video_));
        gst_app_src_end_of_stream(GST_APP_SRC(audio_));
        p = pipeline_;
        video = video_;
        audio = audio_;
        pipeline_ = video_ = audio_ = nullptr;
    }
    wait_for_end(p, 20 * GST_SECOND, error);
    gst_element_set_state(p, GST_STATE_NULL);
    gst_object_unref(video);
    gst_object_unref(audio);
    gst_object_unref(p);
}

bool Recorder::active() {
    std::lock_guard g(lock_);
    return pipeline_ != nullptr;
}

bool Recorder::resized() {
    std::lock_guard g(lock_);
    return resized_;
}

RecordedPart Recorder::part(const std::string &path) {
    std::lock_guard g(lock_);
    return {path, width_ & ~1, height_ & ~1, start_, last_picture_};
}

namespace {
struct Joining {
    GstElement *video, *audio;
    GstClockTime offset = 0, last = 0;
    std::atomic<unsigned> passed{0};
};

// Passes one decoded picture or piece of sound on, at its place in the whole recording. Waits while the encoder is busy.
GstFlowReturn pass_on(GstAppSink *sink, gpointer data) {
    auto *joining = (Joining *)data;
    GstSample *s = gst_app_sink_pull_sample(sink);
    if (!s) return GST_FLOW_EOS;
    bool picture = !strcmp(GST_OBJECT_NAME(sink), "pictures");
    GstBuffer *b = gst_buffer_copy(gst_sample_get_buffer(s));
    GstClockTime t = gst_segment_to_stream_time(gst_sample_get_segment(s), GST_FORMAT_TIME, GST_BUFFER_PTS(b));
    if (!GST_CLOCK_TIME_IS_VALID(t)) t = 0;
    t += joining->offset;
    if (picture) joining->last = t = std::max(t, joining->last + kStep);
    GST_BUFFER_PTS(b) = t;
    GST_BUFFER_DTS(b) = GST_CLOCK_TIME_NONE;
    GstAppSrc *to = GST_APP_SRC(picture ? joining->video : joining->audio);
    gst_app_src_set_caps(to, gst_sample_get_caps(s));
    gst_sample_unref(s);
    joining->passed++;
    return gst_app_src_push_buffer(to, b);
}

GstElement *part_named(GstElement *pipeline, const char *name) { return gst_bin_get_by_name(GST_BIN(pipeline), name); }
}  // namespace

bool join_parts(const std::vector<RecordedPart> &parts, const std::string &path, GstContext *device, std::string encoder,
                const std::atomic<bool> &cancel, std::string &error) {
    int width = 0, height = 0;
    for (auto &part : parts) {
        width = std::max(width, part.width);
        height = std::max(height, part.height);
    }
    const std::string encode = choose_encoder(width, height, encoder);
    const std::string queue = "queue max-size-buffers=0 max-size-bytes=0 max-size-time=0 ! mux. ";
    if (encode.empty() || !device) {
        error = "no video encoder";
        return false;
    }
    GstElement *out = parse("appsrc name=video ! " + encode + " ! h264parse ! " + queue +
                            "appsrc name=audio ! audiorate ! audioconvert ! avenc_aac bitrate=192000 ! aacparse ! " + queue +
                            "mp4mux name=mux ! filesink name=file", error);
    if (!out) return false;
    gst_element_set_context(out, device);
    GstElement *file = part_named(out, "file");
    g_object_set(file, "location", path.c_str(), nullptr);
    gst_object_unref(file);
    Joining joining;
    joining.video = part_named(out, "video");
    joining.audio = part_named(out, "audio");
    for (GstElement *source : {joining.video, joining.audio})
        g_object_set(source, "format", GST_FORMAT_TIME, "block", TRUE, "max-buffers", (guint64)8, "max-bytes", (guint64)0,
                     "max-time", (guint64)0, nullptr);
    gst_element_set_state(out, GST_STATE_PLAYING);

    // Waits for the end of `p` while watching for trouble in the output.
    auto finished = [&](GstElement *p) {
        unsigned passed = joining.passed;
        for (int idle = 0;; idle++) {
            if (passed != joining.passed) idle = 0;
            passed = joining.passed;
            if (idle > 200) { error = "it got stuck"; return false; }
            if (cancel) { error = "stopped early"; return false; }
            std::string trouble;
            GstBus *bus = gst_element_get_bus(p);
            GstMessage *m = gst_bus_timed_pop_filtered(bus, 100 * GST_MSECOND, (GstMessageType)(GST_MESSAGE_EOS | GST_MESSAGE_ERROR));
            gst_object_unref(bus);
            if (!m && p != out) {
                bus = gst_element_get_bus(out);
                m = gst_bus_pop_filtered(bus, GST_MESSAGE_ERROR);
                gst_object_unref(bus);
            }
            if (!m) continue;
            bool ok = GST_MESSAGE_TYPE(m) == GST_MESSAGE_EOS;
            if (!ok) {
                GError *err = nullptr;
                gst_message_parse_error(m, &err, nullptr);
                error = err->message;
                g_error_free(err);
            }
            gst_message_unref(m);
            return ok;
        }
    };

    GstElementFactory *hardware = gst_element_factory_find("d3d11h264dec");
    const std::string decode = hardware ? "d3d11h264dec" : "avdec_h264 ! videoconvert ! d3d11upload";
    if (hardware) gst_object_unref(hardware);
    bool ok = true;
    for (auto &part : parts) {
        GstElement *in = parse(
            "filesrc name=file ! qtdemux name=demux demux.video_0 ! queue max-size-buffers=0 max-size-bytes=0 max-size-time=10000000000 ! "
            "h264parse ! " + decode + " ! d3d11convert add-borders=true ! video/x-raw(memory:D3D11Memory),format=NV12,width=" +
            std::to_string(width) + ",height=" + std::to_string(height) + ",pixel-aspect-ratio=1/1,colorimetry=bt709 ! "
            "appsink name=pictures sync=false max-buffers=2 "
            "demux.audio_0 ! queue max-size-buffers=0 max-size-bytes=0 max-size-time=10000000000 ! aacparse ! avdec_aac ! audioconvert ! "
            "audio/x-raw,format=S16LE,layout=interleaved,rate=44100,channels=2 ! appsink name=sound sync=false max-buffers=8", error);
        if (!in) { ok = false; break; }
        gst_element_set_context(in, device);
        joining.offset = part.start - parts[0].start;
        file = part_named(in, "file");
        g_object_set(file, "location", part.path.c_str(), nullptr);
        gst_object_unref(file);
        GstAppSinkCallbacks callbacks{};
        callbacks.new_sample = pass_on;
        for (const char *name : {"pictures", "sound"}) {
            GstElement *sink = part_named(in, name);
            gst_app_sink_set_callbacks(GST_APP_SINK(sink), &callbacks, &joining, nullptr);
            gst_object_unref(sink);
        }
        gst_element_set_state(in, GST_STATE_PLAYING);
        ok = finished(in);
        if (!ok) gst_element_set_state(out, GST_STATE_NULL);  // lets go of a waiting pass_on
        gst_element_set_state(in, GST_STATE_NULL);
        gst_object_unref(in);
        if (!ok) break;
    }
    if (ok) {
        gst_app_src_end_of_stream(GST_APP_SRC(joining.video));
        gst_app_src_end_of_stream(GST_APP_SRC(joining.audio));
        ok = finished(out);
    }
    gst_element_set_state(out, GST_STATE_NULL);
    gst_object_unref(joining.video);
    gst_object_unref(joining.audio);
    gst_object_unref(out);
    // The separate files are deleted after this, so be sure that everything is in.
    GstClockTime all = parts.back().start - parts[0].start + parts.back().length;
    if (ok && joining.last + 500 * GST_MSECOND < all) {
        error = "the end is missing";
        ok = false;
    }
    return ok;
}

bool save_picture(GstSample *sample, const std::string &path, std::string &error) {
    GstElement *p = parse("appsrc name=source ! d3d11upload ! d3d11convert ! video/x-raw(memory:D3D11Memory),format=BGRA ! "
                          "d3d11download ! videoconvert ! pngenc ! filesink name=file", error);
    if (!p) return false;
    GstElement *file = gst_bin_get_by_name(GST_BIN(p), "file"), *source = gst_bin_get_by_name(GST_BIN(p), "source");
    g_object_set(file, "location", path.c_str(), nullptr);
    g_object_set(source, "caps", gst_sample_get_caps(sample), "format", GST_FORMAT_TIME, nullptr);
    gst_element_set_state(p, GST_STATE_PLAYING);
    GstBuffer *b = gst_buffer_copy(gst_sample_get_buffer(sample));
    GST_BUFFER_PTS(b) = 0;
    gst_app_src_push_buffer(GST_APP_SRC(source), b);
    gst_app_src_end_of_stream(GST_APP_SRC(source));
    bool ok = wait_for_end(p, 10 * GST_SECOND, error);
    gst_element_set_state(p, GST_STATE_NULL);
    gst_object_unref(file);
    gst_object_unref(source);
    gst_object_unref(p);
    return ok;
}
