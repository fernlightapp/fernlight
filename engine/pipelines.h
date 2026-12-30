// SPDX-License-Identifier: GPL-3.0-or-later
#pragma once
#include <gst/gst.h>
#include <cstdint>
#include <functional>
#include <mutex>
#include <string>

// Shared by both pipelines: an appsrc pipeline running on the receiver's clock.
// Not thread safe; the receiver serialises calls.
class Pipeline {
public:
    virtual ~Pipeline() { stop(); }
    bool running() const { return pipeline_ != nullptr; }
    void stop();
    bool poll_error(std::string &message);

protected:
    bool launch(const std::string &description, const char *caps, GstClock *clock, std::string &error);
    bool play(std::string &error);
    void push(const uint8_t *data, int size, GstClockTime pts, bool interrupted = false);
    GstClockTime base_time() const { return gst_element_get_base_time(pipeline_); }

    GstElement *pipeline_ = nullptr;
    GstElement *source_ = nullptr;
};

class VideoPipeline : public Pipeline {
public:
    using SizeFn = std::function<void(int, int)>;
    bool start(GstClock *clock, void *hwnd, SizeFn on_size, std::string &error);
    // A picture from before the pipeline's start is shown at once.
    void push_frame(const uint8_t *data, int size, uint64_t time);
    uint64_t rendered() const;
    std::string timing() const;     // development only: what the pipeline adds, as JSON members
    GstSample *current() const;     // the picture on screen; null without one. Unref it.
    GstContext *device() const;     // the graphics device it lives on; may be null. Unref it.
    GstClockTime started() const { return pipeline_ ? base_time() : 0; }
    std::function<void(GstBuffer *, GstCaps *, int, int, GstClockTime)> tap;  // every picture and when it's due; called on a media thread

private:
    static GstPadProbeReturn on_sink(GstPad *pad, GstPadProbeInfo *info, gpointer self);
    SizeFn on_size_;
    int width_ = 0, height_ = 0;  // only for on_sink
};

// Shows the same decoded pictures in a second window. Thread safe. start() and stop() need the window's own thread to
// be free, because the sink puts a window of its own inside.
class SecondView {
public:
    ~SecondView() { stop(); }
    // `now` is the picture on screen, `base` the start of the first view: both windows then show each picture at the same time.
    bool start(GstSample *now, GstContext *device, GstClock *clock, GstClockTime base, void *hwnd, std::string &error);
    void frame(GstBuffer *buffer, GstCaps *caps);
    void stop();
    bool running();
    bool failed(std::string &error);
    uint64_t rendered();

private:
    std::mutex lock_;
    GstElement *pipeline_ = nullptr, *source_ = nullptr;
};

class AudioPipeline : public Pipeline {
public:
    // AirPlay compression types: 2 = ALAC (music), 4 = AAC-LC, 8 = AAC-ELD (mirroring)
    bool start(GstClock *clock, int type, double volume, std::string &error);
    void push_frame(const uint8_t *data, int size, uint64_t time);
    void set_volume(double volume);
    double volume() const;  // what is really in use
    uint64_t buffer = 0;  // music waits this long (ns), so that short hiccups can't be heard. Used from the next start().
    int ran_out() const { return ran_out_; }  // how often that wasn't enough
    std::string device;  // WASAPI id; empty: Windows' own choice. Used from the next start().
    std::function<void(const float *, int, GstClockTime)> tap;  // 44.1 kHz stereo before the volume; called on a media thread
    int type() const { return running() ? type_ : 0; }

private:
    static GstPadProbeReturn on_sound(GstPad *pad, GstPadProbeInfo *info, gpointer self);
    int type_ = 0;
    GstClock *clock_ = nullptr;
    GstClockTime first_ = 0;   // when the music since the last interruption started
    uint64_t samples_ = 0;     // and how much of it has come
    int ran_out_ = 0;
};
