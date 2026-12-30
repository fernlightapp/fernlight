// SPDX-License-Identifier: GPL-3.0-or-later
// Stream formats and timing follow UxPlay's renderers (GPL-3.0).
#include "pipelines.h"
#include <gst/app/gstappsrc.h>
#include <gst/video/video.h>
#include <gst/video/videooverlay.h>
#include <utility>

namespace {
const char *kH264 = "video/x-h264,stream-format=(string)byte-stream,alignment=(string)au";
const char *kAlac = "audio/x-alac,mpegversion=(int)4,channels=(int)2,rate=(int)44100,stream-format=raw,"
                    "codec_data=(buffer)00000024616c616300000000000001600010280a0e0200ff00000000000000000000ac44";
const char *kAacLc = "audio/mpeg,mpegversion=(int)4,channels=(int)2,rate=(int)44100,stream-format=raw,codec_data=(buffer)1210";
const char *kAacEld = "audio/mpeg,mpegversion=(int)4,channels=(int)2,rate=(int)44100,stream-format=raw,codec_data=(buffer)f8e85000";

bool have(const char *element) {
    GstElementFactory *f = gst_element_factory_find(element);
    if (f) gst_object_unref(f);
    return f != nullptr;
}
}  // namespace

bool Pipeline::launch(const std::string &description, const char *caps, GstClock *clock, std::string &error) {
    stop();
    GError *err = nullptr;
    pipeline_ = gst_parse_launch(description.c_str(), &err);
    if (err) {
        error = err->message;
        g_error_free(err);
        if (pipeline_) gst_object_unref(pipeline_);
        pipeline_ = nullptr;
        return false;
    }
    gst_pipeline_use_clock(GST_PIPELINE(pipeline_), clock);
    source_ = gst_bin_get_by_name(GST_BIN(pipeline_), "source");
    GstCaps *c = gst_caps_from_string(caps);
    g_object_set(source_, "caps", c, "stream-type", 0, "is-live", TRUE, "format", GST_FORMAT_TIME, nullptr);
    gst_caps_unref(c);
    return true;
}

bool Pipeline::play(std::string &error) {
    if (gst_element_set_state(pipeline_, GST_STATE_PLAYING) != GST_STATE_CHANGE_FAILURE) return true;
    if (!poll_error(error)) error = "the media pipeline did not start";
    stop();
    return false;
}

void Pipeline::push(const uint8_t *data, int size, GstClockTime pts, bool interrupted) {
    GstBuffer *b = gst_buffer_new_memdup(data, size);
    if (interrupted) GST_BUFFER_FLAG_SET(b, GST_BUFFER_FLAG_DISCONT);
    GST_BUFFER_PTS(b) = pts;
    gst_app_src_push_buffer(GST_APP_SRC(source_), b);
}

void Pipeline::stop() {
    if (!pipeline_) return;
    gst_element_set_state(pipeline_, GST_STATE_NULL);
    if (source_) gst_object_unref(source_);
    gst_object_unref(pipeline_);
    source_ = pipeline_ = nullptr;
}

static bool take_error(GstElement *pipeline, std::string &message) {
    GstBus *bus = gst_element_get_bus(pipeline);
    bool found = false;
    while (GstMessage *m = gst_bus_pop(bus)) {
        if (!found && GST_MESSAGE_TYPE(m) == GST_MESSAGE_ERROR) {
            GError *err = nullptr;
            gst_message_parse_error(m, &err, nullptr);
            message = std::string(GST_MESSAGE_SRC_NAME(m)) + ": " + err->message;
            g_error_free(err);
            found = true;
        }
        gst_message_unref(m);
    }
    gst_object_unref(bus);
    return found;
}

bool Pipeline::poll_error(std::string &message) { return pipeline_ && take_error(pipeline_, message); }

bool VideoPipeline::start(GstClock *clock, void *hwnd, SizeFn on_size, std::string &error) {
    const char *decode = have("d3d11h264dec") ? "d3d11h264dec" : "avdec_h264 ! videoconvert";
    // Late frames are shown rather than dropped: the newest picture matters more than exact timing.
    if (!launch(std::string("appsrc name=source ! queue ! h264parse ! ") + decode +
                    " ! d3d11videosink name=sink sync=true qos=false max-lateness=-1 force-aspect-ratio=true",
                kH264, clock, error))
        return false;
    on_size_ = std::move(on_size);
    GstElement *sink = gst_bin_get_by_name(GST_BIN(pipeline_), "sink");
    if (hwnd) gst_video_overlay_set_window_handle(GST_VIDEO_OVERLAY(sink), (guintptr)hwnd);
    GstPad *pad = gst_element_get_static_pad(sink, "sink");
    gst_pad_add_probe(pad, (GstPadProbeType)(GST_PAD_PROBE_TYPE_EVENT_DOWNSTREAM | GST_PAD_PROBE_TYPE_BUFFER), on_sink, this, nullptr);
    gst_object_unref(pad);
    gst_object_unref(sink);
    return play(error);
}

GstPadProbeReturn VideoPipeline::on_sink(GstPad *pad, GstPadProbeInfo *info, gpointer data) {
    auto *self = static_cast<VideoPipeline *>(data);
    if (info->type & GST_PAD_PROBE_TYPE_BUFFER) {
        GstBuffer *b = GST_PAD_PROBE_INFO_BUFFER(info);
        GstCaps *caps = gst_pad_get_current_caps(pad);
        if (self->tap && caps && GST_BUFFER_PTS_IS_VALID(b)) self->tap(b, caps, self->width_, self->height_, self->base_time() + GST_BUFFER_PTS(b));
        if (caps) gst_caps_unref(caps);
        return GST_PAD_PROBE_OK;
    }
    GstEvent *event = GST_PAD_PROBE_INFO_EVENT(info);
    if (GST_EVENT_TYPE(event) == GST_EVENT_CAPS) {
        GstCaps *caps = nullptr;
        GstVideoInfo v;
        gst_event_parse_caps(event, &caps);
        if (gst_video_info_from_caps(&v, caps)) self->on_size_(self->width_ = v.width, self->height_ = v.height);
    }
    return GST_PAD_PROBE_OK;
}

GstSample *VideoPipeline::current() const {
    if (!pipeline_) return nullptr;
    GstElement *sink = gst_bin_get_by_name(GST_BIN(pipeline_), "sink");
    GstSample *sample = nullptr;
    g_object_get(sink, "last-sample", &sample, nullptr);
    gst_object_unref(sink);
    return sample;
}

GstContext *VideoPipeline::device() const {
    if (!pipeline_) return nullptr;
    GstElement *sink = gst_bin_get_by_name(GST_BIN(pipeline_), "sink");
    GstContext *context = gst_element_get_context(sink, "gst.d3d11.device.handle");
    gst_object_unref(sink);
    return context;
}

void VideoPipeline::push_frame(const uint8_t *data, int size, uint64_t time) {
    if (!pipeline_) return;
    GstClockTime base = base_time();
    push(data, size, time > base ? time - base : 0);
}

static uint64_t sink_rendered(GstElement *pipeline) {
    GstElement *sink = gst_bin_get_by_name(GST_BIN(pipeline), "sink");
    GstStructure *stats = nullptr;
    guint64 n = 0;
    g_object_get(sink, "stats", &stats, nullptr);
    if (stats) {
        gst_structure_get_uint64(stats, "rendered", &n);
        gst_structure_free(stats);
    }
    gst_object_unref(sink);
    return n;
}

uint64_t VideoPipeline::rendered() const { return pipeline_ ? sink_rendered(pipeline_) : 0; }

std::string VideoPipeline::timing() const {
    if (!pipeline_) return "";
    GstClockTime used = gst_pipeline_get_configured_latency(GST_PIPELINE(pipeline_));
    return ",\"latency_ms\":" + std::to_string(GST_CLOCK_TIME_IS_VALID(used) ? (long long)(used / 1000000) : -1);
}

bool SecondView::start(GstSample *now, GstContext *device, GstClock *clock, GstClockTime base, void *hwnd, std::string &error) {
    stop();
    GError *err = nullptr;
    GstElement *p = gst_parse_launch("appsrc name=source ! d3d11upload ! d3d11videosink name=sink sync=true qos=false max-lateness=-1 "
                                     "force-aspect-ratio=true", &err);
    if (err) {
        error = err->message;
        g_error_free(err);
        if (p) gst_object_unref(p);
        return false;
    }
    if (device) gst_element_set_context(p, device);
    gst_pipeline_use_clock(GST_PIPELINE(p), clock);
    gst_element_set_start_time(p, GST_CLOCK_TIME_NONE);
    gst_element_set_base_time(p, base);
    GstElement *sink = gst_bin_get_by_name(GST_BIN(p), "sink"), *source = gst_bin_get_by_name(GST_BIN(p), "source");
    gst_video_overlay_set_window_handle(GST_VIDEO_OVERLAY(sink), (guintptr)hwnd);
    gst_object_unref(sink);
    g_object_set(source, "caps", gst_sample_get_caps(now), "stream-type", 0, "is-live", TRUE, "format", GST_FORMAT_TIME,
                 "max-buffers", (guint64)4, "max-bytes", (guint64)0, "max-time", (guint64)0, "leaky-type", GST_APP_LEAKY_TYPE_DOWNSTREAM, nullptr);
    if (gst_element_set_state(p, GST_STATE_PLAYING) == GST_STATE_CHANGE_FAILURE) {
        error = "the second window did not start";
        gst_element_set_state(p, GST_STATE_NULL);
        gst_object_unref(source);
        gst_object_unref(p);
        return false;
    }
    gst_app_src_push_buffer(GST_APP_SRC(source), gst_buffer_ref(gst_sample_get_buffer(now)));  // more may not come for a while
    std::lock_guard g(lock_);
    pipeline_ = p;
    source_ = source;
    return true;
}

void SecondView::frame(GstBuffer *buffer, GstCaps *caps) {
    std::lock_guard g(lock_);
    if (!pipeline_) return;
    gst_app_src_set_caps(GST_APP_SRC(source_), caps);
    gst_app_src_push_buffer(GST_APP_SRC(source_), gst_buffer_ref(buffer));
}

void SecondView::stop() {
    GstElement *p, *source;
    {
        std::lock_guard g(lock_);
        p = std::exchange(pipeline_, nullptr);
        source = std::exchange(source_, nullptr);
    }
    if (!p) return;
    gst_element_set_state(p, GST_STATE_NULL);
    gst_object_unref(source);
    gst_object_unref(p);
}

bool SecondView::running() {
    std::lock_guard g(lock_);
    return pipeline_ != nullptr;
}

bool SecondView::failed(std::string &error) {
    std::lock_guard g(lock_);
    return pipeline_ && take_error(pipeline_, error);
}

uint64_t SecondView::rendered() {
    std::lock_guard g(lock_);
    return pipeline_ ? sink_rendered(pipeline_) : 0;
}

bool AudioPipeline::start(GstClock *clock, int type, double volume, std::string &error) {
    if (type != 2 && type != 4 && type != 8) {
        error = "unknown audio type " + std::to_string(type);
        return false;
    }
    bool music = type == 2;
    // Mirroring audio is timed against the picture. Music plays as it arrives, or with a buffer, one packet after the other.
    clock_ = clock;
    samples_ = 0;
    if (!launch(std::string("appsrc name=source ! queue ! ") + (music ? "avdec_alac" : "avdec_aac") +
                    " ! audioconvert ! capsfilter name=plain caps=audio/x-raw,format=F32LE,layout=interleaved,rate=44100,channels=2 ! audioresample quality=10 ! volume name=volume ! wasapi2sink name=sink sync=" +
                    (music && !buffer ? "false" : "true"),
                music ? kAlac : type == 4 ? kAacLc : kAacEld, clock, error))
        return false;
    type_ = type;
    set_volume(volume);
    GstElement *plain = gst_bin_get_by_name(GST_BIN(pipeline_), "plain");
    GstPad *pad = gst_element_get_static_pad(plain, "src");
    gst_pad_add_probe(pad, GST_PAD_PROBE_TYPE_BUFFER, on_sound, this, nullptr);
    gst_object_unref(pad);
    gst_object_unref(plain);
    if (!device.empty()) {
        GstElement *sink = gst_bin_get_by_name(GST_BIN(pipeline_), "sink");
        g_object_set(sink, "device", device.c_str(), nullptr);
        gst_object_unref(sink);
    }
    if (play(error)) return true;
    if (device.empty()) return false;
    device.clear();  // that speaker is gone: use Windows' own choice
    error.clear();
    return start(clock, type, volume, error);
}

GstPadProbeReturn AudioPipeline::on_sound(GstPad *, GstPadProbeInfo *info, gpointer data) {
    auto *self = static_cast<AudioPipeline *>(data);
    GstBuffer *b = GST_PAD_PROBE_INFO_BUFFER(info);
    GstMapInfo m;
    if (!self->tap || !gst_buffer_map(b, &m, GST_MAP_READ)) return GST_PAD_PROBE_OK;
    GstClockTime time;
    if (GST_BUFFER_PTS_IS_VALID(b) && self->type_ != 2) time = self->base_time() + GST_BUFFER_PTS(b);
    else {  // music has no times of its own
        GstClock *clock = gst_element_get_clock(self->pipeline_);
        time = clock ? gst_clock_get_time(clock) : 0;
        if (clock) gst_object_unref(clock);
    }
    if (time) self->tap((const float *)m.data, (int)(m.size / (2 * sizeof(float))), time);
    gst_buffer_unmap(b, &m);
    return GST_PAD_PROBE_OK;
}

void AudioPipeline::push_frame(const uint8_t *data, int size, uint64_t time) {
    if (!pipeline_ || size < 1) return;
    // Skip damaged packets: each format has known first bytes.
    int syntax = data[0] >> 5;
    bool ok = type_ == 2 ? data[0] == 0x20 : type_ == 4 ? data[0] == 0xff : syntax == 4 || syntax <= 1;
    if (!ok) return;
    GstClockTime base = base_time();
    if (type_ == 2) {
        if (!buffer) return push(data, size, GST_CLOCK_TIME_NONE);
        GstClockTime now = gst_clock_get_time(clock_), due = first_ + samples_ * GST_SECOND / 44100;
        now = now > base ? now - base : 0;
        if (!samples_ || due < now) {  // the start, or the buffer ran out: fill it again
            if (samples_) ran_out_++;
            due = first_ = now + buffer;
            samples_ = 0;
        }
        samples_ += 352;  // in every packet
        return push(data, size, due, samples_ == 352);
    }
    if (time >= base) push(data, size, time - base);
}

double AudioPipeline::volume() const {
    double now = -1;
    if (!pipeline_) return now;
    GstElement *v = gst_bin_get_by_name(GST_BIN(pipeline_), "volume");
    g_object_get(v, "volume", &now, nullptr);
    gst_object_unref(v);
    return now;
}

void AudioPipeline::set_volume(double volume) {
    if (!pipeline_) return;
    GstElement *v = gst_bin_get_by_name(GST_BIN(pipeline_), "volume");
    g_object_set(v, "volume", volume, nullptr);
    gst_object_unref(v);
}
