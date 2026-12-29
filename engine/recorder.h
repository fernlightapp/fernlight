// SPDX-License-Identifier: GPL-3.0-or-later
#pragma once
#include <gst/gst.h>
#include <atomic>
#include <cstdint>
#include <mutex>
#include <string>
#include <vector>

// Writes the picture and its sound to an MP4 file. The picture is encoded again, on the graphics card if possible:
// phones rarely send a complete picture, so a copy of their stream could only begin where the session began.
// Times are the receiver's clock. video() and audio() may be called on any thread; the rest on one at a time.
struct RecordedPart;

class Recorder {
public:
    ~Recorder() { std::string ignored; finish(ignored); }
    // `first` is the picture on screen now, `device` its graphics device (may be null). Can take a second.
    bool start(const std::string &path, GstSample *first, GstContext *device, GstClock *clock, int fps, std::string &error);
    void video(GstBuffer *buffer, int width, int height, GstClockTime time);
    void audio(const float *samples, int frames, GstClockTime time);  // 44.1 kHz stereo
    void keep_going(GstSample *current);  // call a few times per second: phones send nothing while the picture stands still
    bool failed(std::string &error);
    void finish(std::string &error);      // blocks until the file is complete
    RecordedPart part(const std::string &path);  // what the last finished file holds
    bool active();
    std::string encoder;                  // the one in use, for the log. Kept: finding it takes a moment
    bool resized();                       // the picture has another size now, so it needs another file

private:
    void push_picture(GstBuffer *buffer, GstClockTime time);
    void push_sound(int64_t until);

    std::mutex lock_;
    GstElement *pipeline_ = nullptr, *video_ = nullptr, *audio_ = nullptr;
    GstBuffer *shown_ = nullptr;  // the last picture
    GstClock *clock_ = nullptr;
    GstClockTime start_ = 0, last_picture_ = 0;
    int width_ = 0, height_ = 0;
    bool resized_ = false;
    std::vector<int16_t> sound_;               // from sample sound_from_ on; silence where nothing arrived
    int64_t sound_from_ = 0, sound_next_ = 0;  // in samples since the start
};

// One file of a recording. Turning the phone changes the picture's size, which needs a new file.
struct RecordedPart {
    std::string path;
    int width = 0, height = 0;
    GstClockTime start = 0, length = 0;
};

// Makes one file out of several, on a canvas that fits each picture without shrinking it. Takes a while; `cancel` ends it early.
bool join_parts(const std::vector<RecordedPart> &parts, const std::string &path, GstContext *device, std::string encoder,
                const std::atomic<bool> &cancel, std::string &error);

// Saves a picture as PNG.
bool save_picture(GstSample *sample, const std::string &path, std::string &error);
