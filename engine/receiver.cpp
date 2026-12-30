// SPDX-License-Identifier: GPL-3.0-or-later
// One AirPlay receiver: UxPlay's protocol library on one side, the media pipelines on the other.
// All state lives in fernlight_receiver, so several can run side by side later.
#include "engine_api.h"
#include "pipelines.h"
#include "recorder.h"
#include <vector>

#include <winsock2.h>
#include <ws2tcpip.h>
#include <iphlpapi.h>
#include <gst/app/gstappsink.h>
#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <condition_variable>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <map>
#include <mutex>
#include <random>
#include <set>
#include <sstream>
#include <thread>

#include "raop.h"
#include "logger.h"

using Clock = std::chrono::steady_clock;
using namespace std::chrono_literals;
namespace fs = std::filesystem;

namespace {
thread_local std::string last_error;

std::string quote(const char *s) {
    std::string out = "\"";
    for (; s && *s; s++) {
        unsigned char c = (unsigned char)*s;
        if (c == '"' || c == '\\') { out += '\\'; out += (char)c; }
        else if (c < 0x20) { char b[8]; snprintf(b, sizeof b, "\\u%04x", c); out += b; }
        else out += (char)c;
    }
    return out + "\"";
}
}  // namespace

struct fernlight_receiver {
    std::string name, data_dir, device_id;
    int width, height, fps;
    bool require_pin;
    fernlight_event_fn on_event;
    void *user;

    raop_t *raop = nullptr;
    dnssd_t *dnssd = nullptr;
    GstClock *clock = nullptr;

    std::mutex lock;  // guards everything below; never held while calling into raop
    void *hwnd = nullptr;
    VideoPipeline video;
    AudioPipeline audio;
    uint64_t clock_offset = 0;  // from the phone's clock to ours
    uint64_t delay = 0;         // the picture and its sound wait this long (ns), so that short hiccups don't show
    uint64_t pictures = 0, picture_age = 0;  // only for the log
    double volume_db = 0, volume = 1, own_volume = 1;  // the phone's, and the one set on this PC
    double gain() const { return volume * own_volume; }
    uint64_t video_shown() { std::lock_guard g(lock); return video.rendered(); }

    // iPhones ask for the volume when they connect and move their own slider to it, so it's kept between runs.
    double saved_db = 0;
    void use_phone_volume(double db) {
        volume_db = std::clamp(db, -144.0, 0.0);
        volume = volume_db <= -30 ? 0 : pow(10.0, 0.05 * volume_db);  // -144 means mute
    }
    void load_volume() {
        double db;
        if (std::ifstream(file("phone-volume.txt")) >> db && std::isfinite(db)) use_phone_volume(db);
        saved_db = volume_db;
    }
    void save_volume() {
        if (volume_db == saved_db) return;
        saved_db = volume_db;
        std::ofstream(file("phone-volume.txt")) << volume_db;
    }
    std::mutex clean_lock;     // guards the next three. Take it before `lock`, never after
    std::atomic<void *> clean_hwnd{nullptr};
    GstClockTime clean_base = 0;
    SecondView clean;          // has its own lock too, for the pictures
    void tend_clean();
    Recorder recorder;         // has its own lock; started and finished by the worker
    std::string record_to;     // where the user wants a recording; empty when not
    bool record_known = false; // the app believes a recording is running
    std::string recording;     // the file being written; only for the worker
    std::vector<RecordedPart> parts;       // the files of this recording so far; only for the worker
    GstContext *record_device = nullptr;  // the graphics device they came from
    std::vector<std::thread> joiners;
    std::atomic<bool> stop_joining{false};
    void tend_recording();
    void join(const std::vector<RecordedPart> &parts, GstContext *device, const std::string &encoder);
    int connections = 0;
    bool heard_feedback = false;
    Clock::time_point last_feedback;
    bool close_when_idle = false;
    Clock::time_point idle_since;
    bool music = false, playing = false;
    Clock::time_point last_audio, flushed_at;
    std::map<std::string, std::string> paired;  // public key -> "device id\tname"
    std::set<std::string> guests;  // keys let in just once
    bool allow_new = true, remember = true;
    std::string active_id;  // the device that is connected
    void save_paired();

    std::thread worker;
    std::condition_variable wake;
    bool quit = false, reset = false;
    std::mutex log_lock;
    std::ofstream log;

    void emit(const std::string &json, const void *data = nullptr, int size = 0) {
        on_event(user, json.c_str(), (const uint8_t *)data, size);
    }
    fs::path file(const char *leaf) const { return fs::u8path(data_dir) / leaf; }
    void write_log(const char *text) {
        // Never store the PIN or the code that controls the phone.
        if (strstr(text, "PIN = ") || strstr(text, "Active-Remote") || strstr(text, "DACP-ID")) return;
        std::lock_guard g(log_lock);
        char at[16];
        time_t now = time(nullptr);
        strftime(at, sizeof at, "%H:%M:%S  ", localtime(&now));
        log << at << text << std::endl;
    }

    bool load_identity();
    void run_worker();
    void emit_playing(bool on) { emit(on ? "{\"event\":\"playback\",\"playing\":true}" : "{\"event\":\"playback\",\"playing\":false}"); }
    void open_video();
    void push_video(const uint8_t *data, int size, uint64_t remote, uint64_t local);
    void set_clock(uint64_t remote, uint64_t local);
};

static fernlight_receiver *self(void *cls) { return static_cast<fernlight_receiver *>(cls); }

// ---- identity and paired devices ----

bool fernlight_receiver::load_identity() {
    std::ifstream in(file("device.txt"));
    if (!(in >> device_id) || device_id.size() != 17) {
        std::random_device rd;
        char id[18];
        // Locally administered address, so it can't clash with real hardware.
        snprintf(id, sizeof id, "%02x:%02x:%02x:%02x:%02x:%02x", (rd() & 0xfc) | 2, rd() & 255, rd() & 255,
                 rd() & 255, rd() & 255, rd() & 255);
        device_id = id;
        std::ofstream out(file("device.txt"));
        out << id << "\n";
        out.flush();
        if (!out) return false;
    }
    std::ifstream list(file("paired.txt"));
    for (std::string line; std::getline(list, line);) {
        size_t tab = line.find('\t');
        if (tab != std::string::npos) paired[line.substr(0, tab)] = line.substr(tab + 1);
    }
    return true;
}

void fernlight_receiver::save_paired() {
    std::ofstream out(file("paired.txt"), std::ios::trunc);
    for (auto &[k, v] : paired) out << k << "\t" << v << "\n";
}

static void on_register_client(void *cls, const char *device, const char *key, const char *name) {
    auto *r = self(cls);
    std::string clean = name ? name : "";
    for (char &c : clean) if ((unsigned char)c < 0x20) c = ' ';
    {
        std::lock_guard g(r->lock);
        if (r->remember) {
            r->paired[key] = std::string(device) + "\t" + clean;
            r->save_paired();
        } else r->guests.insert(key);
    }
    r->emit("{\"event\":\"paired\",\"name\":" + quote(clean.c_str()) + "}");
}

static bool on_check_register(void *cls, const char *key) {
    auto *r = self(cls);
    std::lock_guard g(r->lock);
    return r->paired.count(key) || r->guests.count(key);
}

// ---- connection ----

static const char *on_passwd(void *cls, int *len) {
    *len = self(cls)->require_pin ? -2 : 0;  // -2: a PIN is used instead of a password
    return nullptr;
}

static void on_pin(void *cls, char *pin) {
    auto *r = self(cls);
    bool open;
    {
        std::lock_guard g(r->lock);
        open = r->allow_new;
    }
    if (open) r->emit("{\"event\":\"pin\",\"pin\":" + quote(pin) + "}");
    else {
        raop_set_plist(r->raop, "pin", 0);  // nobody gets to see this PIN, so it must not work either
        r->emit("{\"event\":\"refused\"}");
    }
}

static void on_client_request(void *cls, char *id, char *model, char *name, bool *admit) {
    auto *r = self(cls);
    *admit = true;
    {
        std::lock_guard g(r->lock);
        r->active_id = id ? id : "";
    }
    r->emit("{\"event\":\"connecting\",\"name\":" + quote(name) + ",\"model\":" + quote(model) + "}");
}

static void on_second_client(void *cls) { self(cls)->emit("{\"event\":\"takeover\"}"); }

static void on_conn_init(void *cls) {
    auto *r = self(cls);
    std::lock_guard g(r->lock);
    r->connections++;
}

static void on_conn_destroy(void *cls) {
    auto *r = self(cls);
    bool last;
    {
        std::lock_guard g(r->lock);
        last = --r->connections == 0;
        if (last) {
            r->record_to.clear();
            r->video.stop();
            r->audio.stop();
            r->save_volume();
            r->clock_offset = r->pictures = r->picture_age = 0;
            r->guests.clear();
            r->active_id.clear();
            r->heard_feedback = r->close_when_idle = r->music = r->playing = false;
        }
    }
    if (last) r->emit("{\"event\":\"disconnected\"}");
}

static void on_feedback(void *cls) {
    auto *r = self(cls);
    std::lock_guard g(r->lock);
    r->heard_feedback = true;
    r->last_feedback = Clock::now();
}

static void on_conn_reset(void *cls, int) {
    auto *r = self(cls);
    std::lock_guard g(r->lock);
    r->reset = true;  // the worker does it: this thread can't stop itself
    r->wake.notify_all();
}

static void on_dacp(void *cls, const char *remote, const char *id) {
    self(cls)->emit("{\"event\":\"remote\",\"token\":" + quote(remote) + ",\"id\":" + quote(id) + "}");
}

// ---- video ----

void fernlight_receiver::open_video() {
    std::string error;
    {
        std::lock_guard g(lock);
        close_when_idle = false;
        last_feedback = Clock::now();
        if (video.running()) return;
        auto size = [this](int w, int h) {
            write_log(("picture: " + std::to_string(w) + "x" + std::to_string(h)).c_str());
            emit("{\"event\":\"video_size\",\"width\":" + std::to_string(w) + ",\"height\":" + std::to_string(h) + "}");
        };
        if (video.start(clock, hwnd, size, error)) return;
    }
    emit("{\"event\":\"error\",\"message\":" + quote(error.c_str()) + "}");
}

void fernlight_receiver::push_video(const uint8_t *data, int size, uint64_t remote, uint64_t local) {
    std::lock_guard g(lock);
    set_clock(remote, local);
    video.push_frame(data, size, remote + clock_offset + delay);
    picture_age += get_local_time() - (remote + clock_offset);
    if (++pictures == 300) write_log(("pictures arrive after " + std::to_string((int64_t)picture_age / 300 / 1000000) + " ms").c_str());
}

// Call with the lock held. The first estimate can be a guess, and the two clocks never run equally fast: big mistakes are
// corrected at once, small ones too slowly to notice.
void fernlight_receiver::set_clock(uint64_t remote, uint64_t local) {
    if (!clock_offset) clock_offset = (local ? local : get_local_time()) - remote;
    if (!local) return;
    auto wrong = (int64_t)(local - remote - clock_offset);
    clock_offset += std::abs(wrong) > 100000000 ? wrong : std::clamp<int64_t>(wrong, -50000, 50000);
}

static int on_video_format(void *cls, video_codec_t codec, unsigned short, unsigned short, unsigned short,
                           unsigned short, unsigned short, unsigned short) {
    if (codec != VIDEO_CODEC_H264) return -1;
    self(cls)->open_video();
    return 0;
}

static void on_video(void *cls, raop_ntp_t *, video_decode_struct *d) {
    self(cls)->push_video(d->data, d->data_len, d->ntp_time_remote, d->ntp_time_local);
}

static void on_video_reset(void *cls, reset_type_t) {
    auto *r = self(cls);
    {
        std::lock_guard g(r->lock);
        r->record_to.clear();
        r->video.stop();
        r->clock_offset = 0;
        r->close_when_idle = true;
        r->idle_since = Clock::now();
    }
    r->emit("{\"event\":\"video_stopped\"}");
}

static void on_video_pause(void *cls) { self(cls)->emit("{\"event\":\"video_paused\"}"); }
static void on_video_resume(void *cls) { self(cls)->emit("{\"event\":\"video_resumed\"}"); }

// ---- audio ----

static void on_audio_format(void *cls, unsigned char *ct, unsigned short *, bool *screen, bool *, uint64_t *) {
    auto *r = self(cls);
    std::string error;
    bool ok;
    {
        std::lock_guard g(r->lock);
        r->close_when_idle = r->playing = false;
        r->last_feedback = Clock::now();  // it may have been silent during a pause
        r->music = *ct == 2;
        ok = r->audio.type() == *ct || r->audio.start(r->clock, *ct, r->gain(), error);
    }
    if (!ok) r->emit("{\"event\":\"error\",\"message\":" + quote(error.c_str()) + "}");
    r->emit(std::string("{\"event\":\"audio_started\",\"music\":") + (*ct == 2 && !*screen ? "true" : "false") + "}");
}

static void on_audio(void *cls, raop_ntp_t *, audio_decode_struct *d) {
    auto *r = self(cls);
    bool started = false;
    {
        std::lock_guard g(r->lock);
        r->set_clock(d->ntp_time_remote, d->ntp_time_local);
        r->audio.push_frame(d->data, d->data_len, d->ntp_time_remote + r->clock_offset + r->delay);
        r->last_audio = Clock::now();
        // Stragglers right after a pause don't mean the music is playing again.
        if (r->music && !r->playing && r->last_audio - r->flushed_at > 300ms) r->playing = started = true;
    }
    if (started) r->emit_playing(true);
}

// The phone paused or jumped to another place: throw away what is still waiting to be played.
static void on_audio_flush(void *cls) {
    auto *r = self(cls);
    bool paused;
    std::string error;
    {
        std::lock_guard g(r->lock);
        if (!r->music) return;
        r->flushed_at = Clock::now();
        paused = r->playing;
        r->playing = false;
        if (r->audio.running()) r->audio.start(r->clock, 2, r->gain(), error);
    }
    if (!error.empty()) r->emit("{\"event\":\"error\",\"message\":" + quote(error.c_str()) + "}");
    if (paused) r->emit_playing(false);
}

// This must not end the session: iOS also stops its audio when music is paused, when a locked phone skips a song,
// and while mirroring. If we hang up then, the phone can't resume until its user chooses this PC again.
static void on_audio_stopped(void *cls) {
    auto *r = self(cls);
    {
        std::lock_guard g(r->lock);
        r->audio.stop();
        r->save_volume();
        r->music = r->playing = false;
    }
    r->write_log("audio stopped by the phone");
    r->emit("{\"event\":\"audio_stopped\"}");
}

static double on_get_volume(void *cls) {
    auto *r = self(cls);
    std::lock_guard g(r->lock);
    return r->volume_db;
}

static void on_set_volume(void *cls, float db) {
    auto *r = self(cls);
    std::lock_guard g(r->lock);
    r->use_phone_volume(db);
    r->audio.set_volume(r->gain());
}

static void on_progress(void *cls, uint32_t *start, uint32_t *now, uint32_t *end) {
    // Unsigned subtraction copes with the counter wrapping around.
    char b[96];
    snprintf(b, sizeof b, "{\"event\":\"progress\",\"position\":%.2f,\"duration\":%.2f}",
             (int32_t)(*now - *start) / 44100.0, (*end - *start) / 44100.0);
    self(cls)->emit(b);
}

static void on_cover(void *cls, const void *data, int size) {
    if (data && size > 0) self(cls)->emit("{\"event\":\"cover\"}", data, size);
}

static void on_metadata(void *cls, const void *data, int size) {
    // DMAP: four-letter tag, big-endian length, value. The items sit inside one "mlit".
    auto *p = (const uint8_t *)data;
    auto length = [](const uint8_t *q) { return (uint32_t)q[4] << 24 | q[5] << 16 | q[6] << 8 | q[7]; };
    if (!p || size < 8 || memcmp(p, "mlit", 4)) return;
    std::string title, artist, album;
    bool has_title = false;
    size_t left = std::min<size_t>(size - 8, length(p));
    for (p += 8; left >= 8;) {
        size_t n = length(p);
        left -= 8;
        if (n > left) break;
        std::string value((const char *)p + 8, n);
        if (!memcmp(p, "minm", 4)) { title = value; has_title = true; }
        else if (!memcmp(p, "asar", 4)) artist = value;
        else if (!memcmp(p, "asal", 4)) album = value;
        p += 8 + n;
        left -= n;
    }
    if (!has_title) return;  // a status update, not a song
    self(cls)->emit("{\"event\":\"track\",\"title\":" + quote(title.c_str()) + ",\"artist\":" + quote(artist.c_str()) +
                    ",\"album\":" + quote(album.c_str()) + "}");
}

static void on_log(void *cls, int, const char *text) { self(cls)->write_log(text); }

// ---- the clean window ----

// Runs on the worker, without the lock held: the window's thread may be waiting for that.
void fernlight_receiver::tend_clean() {
    std::lock_guard c(clean_lock);
    GstSample *picture;
    GstContext *device;
    GstClockTime base;
    {
        std::lock_guard g(lock);
        picture = clean_hwnd ? video.current() : nullptr;
        device = picture ? video.device() : nullptr;
        base = video.started();
    }
    std::string error;
    bool failed = clean.failed(error);
    if (clean.running() && (failed || !picture || base != clean_base)) {
        write_log(("clean window stopped after " + std::to_string(clean.rendered()) + " pictures").c_str());
        clean.stop();
    }
    if (picture && !failed && !clean.running()) {
        clean_base = base;
        failed = !clean.start(picture, device, clock, base, clean_hwnd, error);
    }
    if (failed) {
        write_log(("clean window: " + error).c_str());
        clean_hwnd = nullptr;  // until the app asks again
    }
    if (picture) gst_sample_unref(picture);
    if (device) gst_context_unref(device);
}

// ---- recording ----

// "Name.mp4", or "Name (2).mp4" and so on when that exists.
static std::string free_name(const std::string &base, const char *ending) {
    std::error_code ignored;
    std::string path = base + ending;
    for (int i = 2; fs::exists(fs::u8path(path), ignored); i++) path = base + " (" + std::to_string(i) + ")" + ending;
    return path;
}

// Runs on the worker, without the lock held. Opening and closing files can take a while.
void fernlight_receiver::tend_recording() {
    std::string base, error;
    GstSample *picture;
    GstContext *device = nullptr;
    bool closing;
    {
        std::lock_guard g(lock);
        base = record_to;
        closing = quit;
        picture = video.current();
        if (!base.empty()) device = video.device();
    }
    bool was = recorder.active(), broken = recorder.failed(error);
    if (was && !broken) recorder.keep_going(picture);
    if (was && (broken || base.empty() || recorder.resized())) {
        recorder.finish(error);
        if (error.empty()) parts.push_back(recorder.part(recording));
        write_log(error.empty() ? "recording saved" : ("recording failed: " + error).c_str());
        was = false;
    }
    if (error.empty() && !base.empty() && !was) {
        recording = free_name(base, ".mp4");
        if (recorder.start(recording, picture, device, clock, fps, error)) {
            write_log(("recording with " + recorder.encoder).c_str());
            if (parts.empty()) emit("{\"event\":\"recording\",\"on\":true}");
            if (device) std::swap(device, record_device);
        }
    }
    if (picture) gst_sample_unref(picture);
    if (device) gst_context_unref(device);
    if (!error.empty() || (base.empty() && record_known)) {
        {
            std::lock_guard g(lock);
            if (!error.empty()) record_to.clear();
            record_known = !record_to.empty();
        }
        emit("{\"event\":\"recording\",\"on\":false,\"error\":" + quote(error.c_str()) + "}");
        if (parts.size() > 1 && !closing) {
            emit("{\"event\":\"joining\"}");
            joiners.emplace_back([this, parts = parts, device = record_device ? gst_context_ref(record_device) : nullptr,
                                  encoder = recorder.encoder] { join(parts, device, encoder); });
        } else if (!parts.empty()) emit("{\"event\":\"recorded\",\"path\":" + quote(parts.back().path.c_str()) + "}");
        parts.clear();
    }
}

// Runs on a thread of its own. When it doesn't work out, the separate files simply stay.
void fernlight_receiver::join(const std::vector<RecordedPart> &parts, GstContext *device, const std::string &encoder) {
    std::string error, whole = parts[0].path + ".joining";
    std::error_code failed;
    auto began = Clock::now();
    bool ok = join_parts(parts, whole, device, encoder, stop_joining, error);
    if (device) gst_context_unref(device);
    if (ok) {
        fs::rename(fs::u8path(whole), fs::u8path(parts[0].path), failed);  // replaces the first file
        if (failed) { ok = false; error = failed.message(); }
    }
    if (ok) for (size_t i = 1; i < parts.size(); i++) fs::remove(fs::u8path(parts[i].path), failed);
    else fs::remove(fs::u8path(whole), failed);
    auto ms = std::chrono::duration_cast<std::chrono::milliseconds>(Clock::now() - began).count();
    write_log((ok ? "joined " + std::to_string(parts.size()) + " parts in " + std::to_string(ms) + " ms" : "joining failed: " + error).c_str());
    emit("{\"event\":\"recorded\",\"path\":" + quote(parts[0].path.c_str()) + ",\"parts\":" + std::to_string(ok ? 1 : parts.size()) + "}");
}
// ---- worker: jobs that must not run on the library's own threads ----

void fernlight_receiver::run_worker() {
    std::unique_lock g(lock);
    while (!quit) {
        wake.wait_for(g, 250ms);
        if (quit) break;
        if (clean_hwnd) {
            g.unlock();
            tend_clean();
            g.lock();
            if (quit) break;
        }
        if (record_known) {
            g.unlock();
            tend_recording();
            g.lock();
            if (quit) break;
        }
        auto now = Clock::now();
        std::string error, message;
        if (video.poll_error(message)) { record_to.clear(); video.stop(); error = message; }
        if (audio.poll_error(message)) {
            int type = audio.type();
            audio.stop();
            if (audio.device.empty()) error = message;
            else {  // most likely that speaker was unplugged: carry on with Windows' own choice
                audio.device.clear();
                audio.start(clock, type, gain(), error);
            }
        }
        bool lost = connections > 0 && heard_feedback && (video.running() || audio.running()) && now - last_feedback > 15s;
        bool close = close_when_idle && connections > 0 && now - idle_since > 3s;
        if (music && playing && now - last_audio > 2s) {  // paused without telling us, or the network dropped out
            playing = false;
            g.unlock();
            emit_playing(false);
            g.lock();
        }
        if (reset || lost) {
            write_log(lost ? "ending the session: the phone went silent" : "ending the session: reset");
            reset = heard_feedback = false;
            g.unlock();
            raop_stop_httpd(raop);  // ends every connection, which reports "disconnected"
            unsigned short port = raop_get_port(raop);
            if (raop_start_httpd(raop, &port) < 0) error = "could not reopen the network port";
            g.lock();
        } else if (close) {
            write_log("ending the session: mirroring stopped");
            close_when_idle = false;
            g.unlock();
            raop_remove_known_connections(raop);
            g.lock();
        }
        if (!error.empty()) {
            g.unlock();
            write_log(error.c_str());
            emit("{\"event\":\"error\",\"message\":" + quote(error.c_str()) + "}");
            g.lock();
        }
    }
}

// ---- C interface ----

// Phones remember the port of the speaker they chose, so use the same one every time: 7000, AirPlay's usual port,
// or the next one that no program is listening on. Trying to bind wouldn't tell: old connections that are still
// closing would make the port look taken, and Windows can let two programs share one.
template <typename Table>
static void add_listening_ports(ULONG family, std::set<unsigned short> &ports) {
    DWORD size = 0;
    GetExtendedTcpTable(nullptr, &size, FALSE, family, TCP_TABLE_OWNER_PID_LISTENER, 0);
    std::vector<uint64_t> buffer(size / 8 + 128);  // spare room, in case the list grows between the calls
    size = (DWORD)(buffer.size() * 8);
    auto *t = (Table *)buffer.data();
    if (GetExtendedTcpTable(t, &size, FALSE, family, TCP_TABLE_OWNER_PID_LISTENER, 0) != NO_ERROR) return;
    for (DWORD i = 0; i < t->dwNumEntries; i++) ports.insert(ntohs((u_short)t->table[i].dwLocalPort));
}

static unsigned short choose_port() {
    std::set<unsigned short> taken;
    add_listening_ports<MIB_TCPTABLE_OWNER_PID>(AF_INET, taken);
    add_listening_ports<MIB_TCP6TABLE_OWNER_PID>(AF_INET6, taken);
    for (unsigned short port = 7000; port < 7010; port++) if (!taken.count(port)) return port;
    return 0;  // any free port
}
static bool advertise(fernlight_receiver *r) {
    std::vector<char> address;
    for (size_t i = 0; i < r->device_id.size(); i += 3)
        address.push_back((char)std::stoi(r->device_id.substr(i, 2), nullptr, 16));
    int error = 0;
    r->dnssd = dnssd_init(r->name.c_str(), (int)r->name.size(), address.data(), (int)address.size(),
                          r->require_pin ? 1 : 0, &error);
    if (error || !r->dnssd) return false;
    // Same set as UxPlay. Bits 0 and 4 (video handoff) stay off, so apps mirror instead of handing over videos.
    // Bit 27 is the pairing that the PIN needs.
    const int on[] = {1, 2, 5, 6, 7, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 25, 28, 30};
    for (int bit = 0; bit < 64; bit++) dnssd_set_airplay_features(r->dnssd, bit, 0);
    for (int bit : on) dnssd_set_airplay_features(r->dnssd, bit, 1);
    dnssd_set_airplay_features(r->dnssd, 27, r->require_pin);
    return true;
}

fernlight_receiver *fernlight_create(const fernlight_config *c, fernlight_event_fn on_event, void *user) {
    GError *err = nullptr;
    if (!gst_init_check(nullptr, nullptr, &err)) {
        last_error = err ? err->message : "GStreamer did not start";
        if (err) g_error_free(err);
        return nullptr;
    }
    auto *r = new fernlight_receiver;
    r->name = c->name;
    r->data_dir = c->data_dir;
    r->width = c->width;
    r->height = c->height;
    r->fps = c->fps;
    r->require_pin = c->require_pin;
    r->on_event = on_event;
    r->user = user;
    while (r->name.size() > 63 || (!r->name.empty() && r->name.size() == 63 && (r->name.back() & 0x80))) {
        // mDNS allows 63 bytes; drop whole UTF-8 characters.
        while (!r->name.empty() && (r->name.back() & 0xc0) == 0x80) r->name.pop_back();
        if (!r->name.empty()) r->name.pop_back();
    }
    std::error_code ignored;  // keep the previous run's log: it shows how that session ended
    fs::rename(r->file("engine.log"), r->file("engine.previous.log"), ignored);
    r->log.open(r->file("engine.log"), std::ios::trunc);
    // AirPlay timestamps are wall-clock time, so the pipelines use that too.
    r->clock = GST_CLOCK(g_object_new(GST_TYPE_SYSTEM_CLOCK, "clock-type", GST_CLOCK_TYPE_REALTIME, nullptr));
    gst_object_ref_sink(r->clock);
    if (r->name.empty() || !r->load_identity()) {
        last_error = r->name.empty() ? "the receiver needs a name" : "could not write to the data folder";
        fernlight_destroy(r);
        return nullptr;
    }
    r->load_volume();
    r->video.tap = [r](GstBuffer *b, GstCaps *caps, int w, int h, GstClockTime t) {
        r->clean.frame(b, caps);
        r->recorder.video(b, w, h, t);
    };
    r->audio.tap = [r](const float *s, int n, GstClockTime t) { r->recorder.audio(s, n, t); };
    return r;
}

int32_t fernlight_start(fernlight_receiver *r) {
    auto fail = [&](const char *why) { last_error = why; return -1; };
    if (r->raop) return fail("already started");
    ntp_global_init();
    if (!advertise(r)) return fail("could not set up network discovery");

    raop_callbacks_t cb{};
    cb.cls = r;
    cb.audio_process = on_audio;
    cb.video_process = on_video;
    cb.video_pause = on_video_pause;
    cb.video_resume = on_video_resume;
    cb.conn_feedback = on_feedback;
    cb.conn_reset = on_conn_reset;
    cb.video_reset = on_video_reset;
    cb.video_set_codec_and_size = on_video_format;
    cb.conn_init = on_conn_init;
    cb.conn_destroy = on_conn_destroy;
    cb.audio_flush = on_audio_flush;
    cb.video_flush = [](void *) {};
    cb.audio_set_client_volume = on_get_volume;
    cb.audio_set_volume = on_set_volume;
    cb.audio_set_metadata = on_metadata;
    cb.audio_set_coverart = on_cover;
    cb.audio_stop_coverart_rendering = on_audio_stopped;
    cb.audio_set_progress = on_progress;
    cb.audio_get_format = on_audio_format;
    cb.report_client_request = on_client_request;
    cb.second_client = on_second_client;
    cb.display_pin = on_pin;
    cb.register_client = on_register_client;
    cb.check_register = on_check_register;
    cb.passwd = on_passwd;
    cb.export_dacp = on_dacp;

    r->raop = raop_init(&cb);
    if (!r->raop) return fail("could not set up the receiver");
    raop_set_log_callback(r->raop, on_log, r);
    raop_set_log_level(r->raop, LOGGER_INFO);
    if (raop_init2(r->raop, 0, r->device_id.c_str(), r->file("key.pem").u8string().c_str())) {
        // Not fully built, so raop_destroy() can't be used; this small leak only happens on failure.
        r->raop = nullptr;
        return fail("could not create the receiver's key");
    }
    raop_set_plist(r->raop, "width", r->width);
    raop_set_plist(r->raop, "height", r->height);
    raop_set_plist(r->raop, "refreshRate", r->fps);
    raop_set_plist(r->raop, "maxFPS", r->fps);
    if (r->require_pin) raop_set_plist(r->raop, "pin", 0);  // 0: a new random PIN each time
    unsigned short tcp[2] = {0, 0}, udp[3] = {0, 0, 0}, port = choose_port();  // 0: any free port
    raop_set_tcp_ports(r->raop, tcp);
    raop_set_udp_ports(r->raop, udp);
    raop_set_dnssd(r->raop, r->dnssd);
    if (raop_start_httpd(r->raop, &port) < 0 && (port = 0, raop_start_httpd(r->raop, &port) < 0))
        return fail("could not open a network port");
    raop_set_port(r->raop, port);
    if (dnssd_register_raop(r->dnssd, port) || dnssd_register_airplay(r->dnssd, port))
        return fail("could not announce this PC on the network");
    r->worker = std::thread([r] { r->run_worker(); });
    r->emit("{\"event\":\"ready\",\"port\":" + std::to_string(port) + "}");
    return 0;
}

void fernlight_set_window(fernlight_receiver *r, void *hwnd) {
    std::lock_guard g(r->lock);
    r->hwnd = hwnd;
}

void fernlight_set_clean_window(fernlight_receiver *r, void *hwnd) {
    std::lock_guard c(r->clean_lock);
    r->clean.stop();
    r->clean_hwnd = hwnd;
}

uint64_t fernlight_clean_frames(fernlight_receiver *r) { return r->clean.rendered(); }

void fernlight_disconnect(fernlight_receiver *r) {
    std::lock_guard g(r->lock);
    r->reset = true;
    r->wake.notify_all();
}

uint64_t fernlight_video_frames(fernlight_receiver *r) {
    std::lock_guard g(r->lock);
    return r->video.rendered();
}

void fernlight_allow_new(fernlight_receiver *r, int32_t allow) {
    std::lock_guard g(r->lock);
    r->allow_new = allow;
}

void fernlight_remember(fernlight_receiver *r, int32_t remember) {
    std::lock_guard g(r->lock);
    r->remember = remember;
}

void fernlight_cancel_pin(fernlight_receiver *r) {
    if (r->raop && r->require_pin) raop_set_plist(r->raop, "pin", 0);
}

void fernlight_list_devices(fernlight_receiver *r, fernlight_output_fn on_device, void *user) {
    std::map<std::string, std::string> found;  // a device that was paired again has more than one key
    {
        std::lock_guard g(r->lock);
        for (auto &[key, value] : r->paired) {
            size_t tab = value.find('\t');
            found[value.substr(0, tab)] = tab == std::string::npos ? "" : value.substr(tab + 1);
        }
    }
    for (auto &[id, name] : found) on_device(user, id.c_str(), name.c_str());
}

void fernlight_forget_device(fernlight_receiver *r, const char *device_id) {
    std::lock_guard g(r->lock);
    std::string prefix = std::string(device_id) + "\t";
    for (auto i = r->paired.begin(); i != r->paired.end();)
        i = i->second.rfind(prefix, 0) == 0 ? r->paired.erase(i) : std::next(i);
    r->save_paired();
    if (r->active_id != device_id) return;
    r->reset = true;
    r->wake.notify_all();
}

void fernlight_record(fernlight_receiver *r, const char *base) {
    std::lock_guard g(r->lock);
    if (base && !r->video.running()) return;
    r->record_to = base ? base : "";
    if (base) r->record_known = true;
    r->wake.notify_all();
}

int32_t fernlight_screenshot(fernlight_receiver *r, const char *path) {
    GstSample *picture;
    {
        std::lock_guard g(r->lock);
        picture = r->video.current();
    }
    std::string error = "there is no picture yet";
    bool ok = picture && save_picture(picture, path, error);
    if (picture) gst_sample_unref(picture);
    if (!ok) last_error = error;
    return ok ? 0 : -1;
}

void fernlight_set_volume(fernlight_receiver *r, double volume) {
    std::lock_guard g(r->lock);
    r->own_volume = std::clamp(volume, 0.0, 1.0);
    r->audio.set_volume(r->gain());
}

void fernlight_set_smooth(fernlight_receiver *r, int32_t smooth) {
    std::string error;
    {
        std::lock_guard g(r->lock);
        uint64_t delay = smooth ? 250000000 : 0;
        if (r->delay == delay) return;
        r->delay = delay;
        r->audio.buffer = smooth ? 500000000 : 0;
        if (r->audio.running()) r->audio.start(r->clock, r->audio.type(), r->gain(), error);
    }
    if (!error.empty()) r->emit("{\"event\":\"error\",\"message\":" + quote(error.c_str()) + "}");
}

void fernlight_set_output(fernlight_receiver *r, const char *device_id) {
    std::string error;
    {
        std::lock_guard g(r->lock);
        if (r->audio.device == device_id) return;
        r->audio.device = device_id;
        if (r->audio.running()) r->audio.start(r->clock, r->audio.type(), r->gain(), error);
    }
    if (!error.empty()) r->emit("{\"event\":\"error\",\"message\":" + quote(error.c_str()) + "}");
}

void fernlight_destroy(fernlight_receiver *r) {
    if (!r) return;
    r->write_log("closing");
    {
        std::lock_guard g(r->lock);
        r->quit = true;
        r->wake.notify_all();
    }
    if (r->worker.joinable()) r->worker.join();
    {
        std::lock_guard g(r->lock);
        r->record_to.clear();
    }
    if (r->record_known) r->tend_recording();  // completes the file
    r->clean.stop();
    r->stop_joining = true;
    for (auto &t : r->joiners) t.join();
    if (r->record_device) gst_context_unref(r->record_device);
    if (r->dnssd && r->raop) {
        dnssd_unregister_raop(r->dnssd);
        dnssd_unregister_airplay(r->dnssd);
    }
    if (r->raop) raop_destroy(r->raop);
    if (r->dnssd) dnssd_destroy(r->dnssd);
    r->save_volume();
    r->video.stop();
    r->audio.stop();
    if (r->clock) gst_object_unref(r->clock);
    delete r;
}

const char *fernlight_last_error(void) { return last_error.c_str(); }

int32_t fernlight_test_video(fernlight_receiver *r, int32_t width, int32_t height, int32_t frames) {
    std::string d = "videotestsrc pattern=smpte num-buffers=" + std::to_string(frames) +
                    " is-live=true ! video/x-raw,width=" + std::to_string(width) + ",height=" + std::to_string(height) +
                    ",framerate=30/1 ! videoconvert ! openh264enc bitrate=8000000 gop-size=30 ! h264parse config-interval=-1 !"
                    " video/x-h264,stream-format=byte-stream,alignment=au ! appsink name=out sync=false";
    GError *err = nullptr;
    GstElement *p = gst_parse_launch(d.c_str(), &err);
    if (err) {
        last_error = err->message;
        g_error_free(err);
        return -1;
    }
    GstElement *out = gst_bin_get_by_name(GST_BIN(p), "out");
    gst_element_set_state(p, GST_STATE_PLAYING);
    r->open_video();
    int pushed = 0;
    bool fresh = !r->video_shown();
    uint64_t began = 0;
    const char *stall = getenv("FERNLIGHT_TEST_HICCUP");
    int hiccup = stall ? atoi(stall) : 0;
    // How old each picture is when it's shown.
    std::mutex taken_lock;
    std::vector<uint64_t> taken;
    std::atomic<bool> done{false};
    std::string ages;
    std::thread watch([&] {
        uint64_t before = r->video_shown(), seen = 0, total = 0, count = 0, longest = 0, last = 0;
        while (!done) {
            std::this_thread::sleep_for(2ms);
            uint64_t shown = r->video_shown(), now = get_local_time();
            shown = shown > before ? shown - before : 0;
            if (shown == seen) continue;
            std::lock_guard g(taken_lock);
            if (shown > taken.size()) continue;
            if (seen > 20) {  // after the start
                total += now - taken[shown - 1];
                count++;
                longest = std::max(longest, now - last);
            }
            seen = shown;
            last = now;
        }
        ages = ",\"age_ms\":" + std::to_string(count ? (long long)(total / count / 1000000) : -1LL) + ",\"counted\":" + std::to_string(count) + ",\"longest_gap_ms\":" + std::to_string(longest / 1000000);
    });
    while (GstSample *s = gst_app_sink_pull_sample(GST_APP_SINK(out))) {
        GstMapInfo m;
        GstBuffer *b = gst_sample_get_buffer(s);
        gst_buffer_map(b, &m, GST_MAP_READ);
        // A phone's picture is already 80 ms old when it gets here, and the very first one even older.
        const uint64_t frame = 1000000000 / 30;
        if (!pushed) began = get_local_time();
        uint64_t now = std::min<uint64_t>(began + pushed * frame, get_local_time()) - (pushed || !fresh ? 80000000 : 1000000000);
        if (hiccup && pushed % 45 == 44) std::this_thread::sleep_for(std::chrono::milliseconds(hiccup));  // the Wi-Fi stalls, then catches up
        { std::lock_guard g(taken_lock); taken.push_back(now); }
        r->push_video(m.data, (int)m.size, now, now);
        gst_buffer_unmap(b, &m);
        gst_sample_unref(s);
        pushed++;
    }
    gst_element_set_state(p, GST_STATE_NULL);
    gst_object_unref(out);
    gst_object_unref(p);
    std::this_thread::sleep_for(300ms);
    done = true;
    watch.join();
    std::lock_guard g(r->lock);
    r->emit("{\"event\":\"test_done\",\"sent\":" + std::to_string(pushed) +
            ",\"shown_total\":" + std::to_string(r->video.rendered()) + ages + r->video.timing() + "}");
    if (pushed == frames) return 0;
    last_error = "the test encoder stopped early";
    return -1;
}

int32_t fernlight_test_music(fernlight_receiver *r, int32_t tone) {
    // An uncompressed ALAC packet of 352 silent stereo samples.
    std::vector<unsigned char> packet(1412);
    packet[0] = 0x20;
    packet[2] = 0x02;
    packet[1410] = 0x01;
    packet[1411] = 0xc0;
    int sample = 0;
    auto fill = [&] {  // the samples start at bit 23
        for (int i = 0; i < 704; i++) {
            auto v = (uint16_t)(int16_t)(8000 * sin(sample++ / 2 * 0.0627));  // 440 Hz
            for (int b = 0; b < 16; b++) {
                int at = 23 + i * 16 + b, bit = v >> (15 - b) & 1;
                packet[at / 8] = (packet[at / 8] & ~(0x80 >> at % 8)) | (bit ? 0x80 >> at % 8 : 0);
            }
        }
    };
    auto play = [&](int packets) {
        for (int i = 0; i < packets; i++) {
            if (tone) fill();
            audio_decode_struct d{};
            d.data = packet.data();
            d.data_len = (int)packet.size();
            d.ntp_time_local = d.ntp_time_remote = get_local_time();
            on_audio(r, nullptr, &d);
            std::this_thread::sleep_for(8ms);
        }
    };
    if (tone == 2) {  // 8 seconds at exactly the right speed, in which the Wi-Fi stalls twice and then catches up
        unsigned char type = 2;
        unsigned short samples = 352;
        bool screen = false, media = true;
        uint64_t format = 0x40000;
        on_audio_format(r, &type, &samples, &screen, &media, &format);
        const char *stall = getenv("FERNLIGHT_TEST_HICCUP");
        auto began = Clock::now(), held = began;
        for (int i = 0; i < 1000; i++) {
            if (i == 375 || i == 700) held = Clock::now() + std::chrono::milliseconds(stall ? atoi(stall) : 0);
            std::this_thread::sleep_until(std::max(held, began + i * std::chrono::microseconds(7982)));
            fill();
            audio_decode_struct d{};
            d.data = packet.data();
            d.data_len = (int)packet.size();
            d.ntp_time_local = d.ntp_time_remote = get_local_time();
            on_audio(r, nullptr, &d);
        }
        std::this_thread::sleep_for(700ms);
        int ran_out;
        { std::lock_guard g(r->lock); ran_out = r->audio.ran_out(); }
        r->emit("{\"event\":\"test_done\",\"ran_out\":" + std::to_string(ran_out) + "}");
        on_audio_stopped(r);
        return 0;
    }
    unsigned char type = 2;
    unsigned short samples = 352;
    bool screen = false, media = true;
    uint64_t format = 0x40000;
    on_audio_format(r, &type, &samples, &screen, &media, &format);
    play(60);
    on_audio_flush(r);
    play(5);  // stragglers
    std::this_thread::sleep_for(500ms);
    double in_use;
    { std::lock_guard g(r->lock); in_use = r->audio.volume(); }
    r->emit("{\"event\":\"test_volume\",\"value\":" + std::to_string(in_use) + "}");
    r->emit("{\"event\":\"test_paused\"}");
    play(60);
    std::this_thread::sleep_for(2600ms);
    on_audio_stopped(r);
    return 0;
}
