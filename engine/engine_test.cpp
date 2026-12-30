// SPDX-License-Identifier: GPL-3.0-or-later
// Checks the engine without an iPhone: network replies, PIN, access control, rotation and clean shutdown.
// Usage: engine_test <empty data folder> [--access]
#include <winsock2.h>
#include <ws2tcpip.h>
#include <cstdio>
#include <cstring>
#include <mutex>
#include <string>
#include <vector>
#include "engine_api.h"

static std::mutex lock;
static std::vector<std::string> events;
static int failures = 0;

static void on_event(void *, const char *json, const uint8_t *, int32_t) {
    std::lock_guard g(lock);
    static const DWORD began = GetTickCount();
    if (strstr(json, "record") || strstr(json, "test_done")) printf("      %5lu ms  %s\n", (unsigned long)(GetTickCount() - began), json);
    events.push_back(json);
}
static bool saw(const char *text) {
    std::lock_guard g(lock);
    for (auto &e : events) if (e.find(text) != std::string::npos) return true;
    return false;
}
static bool wait_for(const char *text, int ms = 5000) {
    for (; ms > 0 && !saw(text); ms -= 50) Sleep(50);
    return saw(text);
}
static void check(bool ok, const char *what) {
    printf("%s  %s\n", ok ? "PASS" : "FAIL", what);
    fflush(stdout);
    if (!ok) failures++;
}

static SOCKET connect_to(int port, const char *from = nullptr) {
    SOCKET s = socket(AF_INET, SOCK_STREAM, 0);
    sockaddr_in a{};
    a.sin_family = AF_INET;
    a.sin_port = htons((u_short)port);
    a.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    if (from) {  // pretend to be another device
        sockaddr_in b{};
        b.sin_family = AF_INET;
        b.sin_addr.s_addr = inet_addr(from);
        bind(s, (sockaddr *)&b, sizeof b);
    }
    DWORD timeout = 3000;
    setsockopt(s, SOL_SOCKET, SO_RCVTIMEO, (char *)&timeout, sizeof timeout);
    if (connect(s, (sockaddr *)&a, sizeof a)) { closesocket(s); return INVALID_SOCKET; }
    return s;
}
static std::string ask(SOCKET s, const char *line, const char *extra = "", const char *body = "") {
    std::string q = std::string(line) + " RTSP/1.0\r\nCSeq: 1\r\n" + extra + "\r\n" + body;
    send(s, q.data(), (int)q.size(), 0);
    char buffer[8192];
    int n = recv(s, buffer, sizeof buffer, 0);
    return n > 0 ? std::string(buffer, n) : "";
}

// A binary property list with one dictionary, as phones send it.
static std::string bplist(const std::vector<std::pair<std::string, std::string>> &items, int data_items) {
    std::vector<std::string> objects(1);
    auto add = [&](const std::string &s, bool data) {
        std::string o(1, (char)((data ? 0x40 : 0x50) | (s.size() < 15 ? s.size() : 15)));
        if (s.size() >= 15) { o += (char)0x10; o += (char)s.size(); }
        objects.push_back(o + s);
        return (char)(objects.size() - 1);
    };
    std::string keys, values;
    for (size_t i = 0; i < items.size(); i++) {
        keys += add(items[i].first, false);
        values += add(items[i].second, (int)i < data_items);  // the first ones are data, the rest text
    }
    objects[0] = std::string(1, (char)(0xd0 | items.size())) + keys + values;
    std::string out = "bplist00", offsets;
    for (auto &o : objects) {
        offsets += (char)(out.size() >> 8);
        offsets += (char)out.size();
        out += o;
    }
    size_t table = out.size();
    std::string trailer(32, '\0');
    trailer[6] = 2;
    trailer[7] = 1;
    trailer[15] = (char)objects.size();
    trailer[30] = (char)(table >> 8);
    trailer[31] = (char)table;
    return out + offsets + trailer;
}
static std::string post(SOCKET s, const char *line, const std::string &body) {
    std::string q = std::string(line) + " RTSP/1.0\r\nCSeq: 1\r\nContent-Type: application/x-apple-binary-plist\r\nContent-Length: " +
                    std::to_string(body.size()) + "\r\n\r\n" + body;
    send(s, q.data(), (int)q.size(), 0);
    char buffer[8192];
    int n = recv(s, buffer, sizeof buffer, 0);
    return n > 0 ? std::string(buffer, n) : "";
}
static void forget_events() { std::lock_guard g(lock); events.clear(); }
static std::string devices(fernlight_receiver *r) {
    std::string all;
    fernlight_list_devices(r, [](void *u, const char *id, const char *name) { *(std::string *)u += std::string(id) + "=" + name + ";"; }, &all);
    return all;
}

// Who may connect. Runs by itself: engine_test <folder> --access
static int test_access(const char *folder) {
    std::string path = std::string(folder) + "\\paired.txt";
    if (FILE *f = fopen(path.c_str(), "wb")) {
        fputs("key1\tAA:01\tOld name\nkey2\tAA:01\tAnna's iPhone\nkey3\tBB:02\tiPad\n", f);
        fclose(f);
    }
    auto start = [&](int pin, int &port) {
        forget_events();
        fernlight_config c{"Fernlight access test", folder, 1920, 1080, 60, pin};
        fernlight_receiver *r = fernlight_create(&c, on_event, nullptr);
        if (r && !fernlight_start(r)) for (auto &e : events) sscanf(e.c_str(), "{\"event\":\"ready\",\"port\":%d", &port);
        return r;
    };
    int port = 0;
    fernlight_receiver *r = start(1, port);
    check(port > 0, "starts with remembered devices");
    if (!port) return 1;
    check(devices(r) == "AA:01=Anna's iPhone;BB:02=iPad;", "lists each remembered device once");
    fernlight_forget_device(r, "AA:01");
    check(devices(r) == "BB:02=iPad;", "forgets a device");

    std::string begin = bplist({{"method", "pin"}, {"user", "CC:03"}}, 0);
    SOCKET s = connect_to(port);
    ask(s, "POST /pair-pin-start");
    check(wait_for("\"pin\":\""), "shows a PIN to a new device");
    check(post(s, "POST /pair-setup-pin", begin).find("200 OK") != std::string::npos, "accepts the start of pairing");
    closesocket(s);
    s = connect_to(port);
    ask(s, "POST /pair-pin-start");
    fernlight_cancel_pin(r);
    check(post(s, "POST /pair-setup-pin", begin).find("403") != std::string::npos, "a PIN that was turned down stops working");
    closesocket(s);
    fernlight_allow_new(r, 0);
    forget_events();
    s = connect_to(port);
    ask(s, "POST /pair-pin-start");
    check(wait_for("\"refused\"") && !saw("\"pin\":\""), "shows no PIN when new devices are switched off");
    check(post(s, "POST /pair-setup-pin", begin).find("403") != std::string::npos, "and accepts none");
    closesocket(s);
    fernlight_destroy(r);

    // One device at a time. Without a PIN, because entering one takes a real phone.
    r = start(0, port);
    check(devices(r) == "BB:02=iPad;", "stays forgotten after a restart");
    auto setup = [&](SOCKET c, const char *id, const char *name) {
        return post(c, "SETUP rtsp://127.0.0.1/1", bplist({{"ekey", std::string(72, 'x')}, {"eiv", std::string(16, 'x')},
            {"deviceID", id}, {"name", name}, {"model", "iPhone1,1"}}, 2));
    };
    SOCKET first = connect_to(port);
    setup(first, "AA:01", "First");
    check(wait_for("\"connecting\",\"name\":\"First\""), "lets the first device in");
    SOCKET second = connect_to(port, "127.0.0.2");
    check(ask(second, "GET /info").find("200 OK") != std::string::npos && !saw("takeover"), "lets a second device look, without asking");
    check(ask(second, "POST /pair-verify").find("409") != std::string::npos, "turns a second device away");
    check(wait_for("\"takeover\""), "asks about the second device");
    char b[8];
    check(recv(second, b, sizeof b, 0) == 0, "hangs up on the second device");
    closesocket(second);
    forget_events();
    second = connect_to(port);
    ask(second, "POST /pair-verify");
    Sleep(200);
    check(!saw("takeover"), "doesn't ask when it's the same device");
    closesocket(second);
    check(!saw("disconnected"), "the first device stays connected");
    fernlight_disconnect(r);
    check(wait_for("disconnected"), "makes room for the second device");
    closesocket(first);
    forget_events();
    second = connect_to(port);
    setup(second, "BB:02", "Second");
    check(wait_for("\"connecting\",\"name\":\"Second\""), "then lets the second device in");
    closesocket(second);
    fernlight_destroy(r);
    printf("%d failed\n", failures);
    return failures != 0;
}

// Recording and screenshots. Runs by itself: engine_test <folder> --record
static int test_record(const char *folder) {
    fernlight_config c{"Fernlight recording test", folder, 1920, 1080, 60, 1};
    fernlight_receiver *r = fernlight_create(&c, on_event, nullptr);
    if (r && getenv("FERNLIGHT_TEST_SMOOTH")) fernlight_set_smooth(r, 1);
    if (!r || fernlight_start(r)) { puts(fernlight_last_error()); return 1; }
    std::string base = std::string(folder) + "\\clip", shot = std::string(folder) + "\\shot.png";
    fernlight_record(r, base.c_str());
    Sleep(400);
    check(!saw("\"recording\""), "doesn't record without a picture");
    check(fernlight_screenshot(r, shot.c_str()) != 0, "takes no screenshot without a picture");
    fernlight_set_volume(r, 0);  // quiet on the speakers, but not in the file
    HANDLE video = CreateThread(nullptr, 0, [](void *p) -> DWORD {
        return fernlight_test_video((fernlight_receiver *)p, 1170, 2532, 150) | fernlight_test_video((fernlight_receiver *)p, 1920, 888, 90);
    }, r, 0, nullptr);
    check(wait_for("\"width\":1170"), "a picture arrives");
    Sleep(500);
    fernlight_record(r, base.c_str());
    check(wait_for("\"on\":true"), "starts recording in the middle");
    HANDLE music = CreateThread(nullptr, 0, [](void *p) -> DWORD { return fernlight_test_music((fernlight_receiver *)p, 1); }, r, 0, nullptr);
    check(fernlight_screenshot(r, shot.c_str()) == 0, "takes a screenshot");
    WaitForSingleObject(video, 30000);
    WaitForSingleObject(music, 30000);
    check(!saw("\"recorded\""), "turning the phone doesn't end the recording");
    Sleep(1500);  // the picture stands still now
    fernlight_record(r, nullptr);
    check(wait_for("\"on\":false,\"error\":\"\""), "stops");
    for (int i = 0; i < 100 && !saw("\"recorded\""); i++) Sleep(100);
    check(saw("clip.mp4\",\"parts\":1"), "makes one file of it");
    check(GetFileAttributesA((base + " (2).mp4").c_str()) == INVALID_FILE_ATTRIBUTES, "leaves no separate files behind");
    fernlight_record(r, base.c_str());
    Sleep(1500);
    fernlight_destroy(r);
    check(saw("clip (2).mp4"), "completes a recording when Fernlight closes");

    base = std::string(folder) + "\\closed";
    r = fernlight_create(&c, on_event, nullptr);
    if (r && getenv("FERNLIGHT_TEST_SMOOTH")) fernlight_set_smooth(r, 1);
    if (!r || fernlight_start(r)) { puts(fernlight_last_error()); return 1; }
    fernlight_test_video(r, 1170, 2532, 20);
    fernlight_record(r, base.c_str());
    Sleep(1000);
    fernlight_record(r, nullptr);
    Sleep(500);
    fernlight_record(r, (base + " short").c_str());  // one still picture, then turned
    Sleep(350);
    fernlight_test_video(r, 1920, 888, 30);
    fernlight_record(r, nullptr);
    for (int i = 0; i < 150 && !saw("short.mp4\",\"parts\":1"); i++) Sleep(100);
    check(saw("short.mp4\",\"parts\":1"), "joins a piece with one still picture");
    Sleep(300);
    fernlight_test_video(r, 1170, 2532, 20);
    check(!saw("\"event\":\"error\""), "no media errors so far");
    { std::lock_guard g(lock); events.clear(); }
    fernlight_record(r, (base + " twice").c_str());
    Sleep(1000);
    fernlight_test_video(r, 1920, 888, 60);
    fernlight_record(r, nullptr);
    check(wait_for("\"joining\""), "starts joining");
    fernlight_destroy(r);
    auto there = [&](const char *end) { return GetFileAttributesA((base + end).c_str()) != INVALID_FILE_ATTRIBUTES; };
    check(there(" twice.mp4") && there(" twice (2).mp4") && !there(" twice.mp4.joining"), "keeps the separate files when closed while joining");
    check(!saw("\"event\":\"error\""), "no media errors");
    printf("%d failed\n", failures);
    return failures != 0;
}

// The second window, for OBS. Runs by itself: engine_test <folder> --clean
static int test_clean(const char *folder) {
    static HWND windows[2];
    HANDLE ready = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    DWORD id;
    HANDLE pump = CreateThread(nullptr, 0, [](void *ready) -> DWORD {
        for (HWND &w : windows)
            w = CreateWindowExW(WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, L"static", L"engine test", WS_POPUP, -4000, 60, 500, 700, nullptr, nullptr, nullptr, nullptr);
        for (HWND w : windows) ShowWindow(w, SW_SHOWNOACTIVATE);
        SetEvent((HANDLE)ready);
        for (MSG m; GetMessageW(&m, nullptr, 0, 0) > 0;) DispatchMessageW(&m);
        return 0;
    }, ready, 0, &id);
    WaitForSingleObject(ready, 5000);
    fernlight_config c{"Fernlight window test", folder, 1920, 1080, 60, 1};
    fernlight_receiver *r = fernlight_create(&c, on_event, nullptr);
    if (!r || fernlight_start(r)) { puts(fernlight_last_error()); return 1; }
    fernlight_set_window(r, windows[0]);
    fernlight_set_clean_window(r, windows[1]);
    if (getenv("FERNLIGHT_TEST_SMOOTH")) fernlight_set_smooth(r, 1);
    Sleep(600);
    check(fernlight_clean_frames(r) == 0, "draws nothing without a phone");
    fernlight_test_video(r, 1170, 2532, 90);
    Sleep(300);
    auto main1 = fernlight_video_frames(r), clean1 = fernlight_clean_frames(r);
    fernlight_test_video(r, 1920, 888, 150);
    Sleep(300);
    auto main = fernlight_video_frames(r), clean = fernlight_clean_frames(r);
    printf("      opening: %llu and %llu pictures; after that: %llu and %llu\n", (unsigned long long)main1, (unsigned long long)clean1,
           (unsigned long long)(main - main1), (unsigned long long)(clean - clean1));
    check(clean1 + 25 >= main1, "the second window opens within a second");
    check(main - main1 >= 148 && clean - clean1 + 1 >= main - main1, "then it shows every picture, also when the phone turns");
    auto t = GetTickCount();
    fernlight_set_clean_window(r, nullptr);
    check(fernlight_clean_frames(r) == 0 && GetTickCount() - t < 2000, "lets go of the window");
    fernlight_test_video(r, 1920, 888, 30);
    check(fernlight_video_frames(r) >= main + 28, "the main window carries on");
    fernlight_set_clean_window(r, windows[1]);
    Sleep(700);
    check(fernlight_clean_frames(r) >= 1, "shows a still picture when opened later");
    fernlight_destroy(r);
    check(!saw("\"event\":\"error\""), "no media errors");
    PostThreadMessageW(id, WM_QUIT, 0, 0);
    WaitForSingleObject(pump, 3000);
    printf("%d failed\n", failures);
    return failures != 0;
}

// Plays a tone that nobody can hear, for measuring the gaps from outside: engine_test <folder> --gaps
static int test_gaps(const char *folder) {
    fernlight_config c{"Fernlight sound test", folder, 1920, 1080, 60, 1};
    fernlight_receiver *r = fernlight_create(&c, on_event, nullptr);
    if (!r) { puts(fernlight_last_error()); return 1; }
    if (getenv("FERNLIGHT_TEST_SMOOTH")) fernlight_set_smooth(r, 1);
    fernlight_set_volume(r, 0.002);
    fernlight_test_music(r, 2);
    fernlight_destroy(r);
    check(!saw("\"event\":\"error\""), "no media errors");
    return failures != 0;
}

int main(int argc, char **argv) {
    if (argc < 2) return 2;
    WSADATA w;
    WSAStartup(MAKEWORD(2, 2), &w);
    if (argc > 2 && !strcmp(argv[2], "--clean")) return test_clean(argv[1]);
    if (argc > 2 && !strcmp(argv[2], "--gaps")) return test_gaps(argv[1]);
    if (argc > 2) return !strcmp(argv[2], "--record") ? test_record(argv[1]) : test_access(argv[1]);
    fernlight_config c{"Fernlight self-test", argv[1], 1920, 1080, 60, 1};
    fernlight_receiver *r = fernlight_create(&c, on_event, nullptr);
    check(r != nullptr, "engine starts");
    if (!r) { puts(fernlight_last_error()); return 1; }
    int started = fernlight_start(r);
    check(started == 0, "announces itself on the network");
    if (started) { puts(fernlight_last_error()); return 1; }
    int port = 0;
    {
        std::lock_guard g(lock);
        for (auto &e : events) sscanf(e.c_str(), "{\"event\":\"ready\",\"port\":%d", &port);
    }

    SOCKET s = connect_to(port);
    std::string info = ask(s, "GET /info");
    check(info.find("200 OK") != std::string::npos && info.find("bplist") != std::string::npos, "describes itself to a phone");
    check(ask(s, "SETUP rtsp://127.0.0.1/1").find("401") != std::string::npos, "refuses a phone that skipped the PIN");
    ask(s, "POST /pair-pin-start");
    check(wait_for("\"pin\":\""), "asks for a PIN");
    closesocket(s);
    check(wait_for("disconnected"), "notices when the phone leaves");

    // Video handoff commands from a device that never entered the PIN.
    for (const char *line : {"POST /play", "GET /playback-info", "POST /rate?value=1.0", "POST /scrub?position=1", "POST /stop",
                             "POST /action", "GET /server-info"}) {
        s = connect_to(port);
        std::string q = std::string(line) + " HTTP/1.1\r\nCSeq: 1\r\nX-Test: 1\r\n\r\n";
        send(s, q.data(), (int)q.size(), 0);
        char b[1024];
        recv(s, b, sizeof b, 0);
        closesocket(s);
        Sleep(100);
    }
    s = connect_to(port);
    check(s != INVALID_SOCKET && ask(s, "GET /info").find("200 OK") != std::string::npos, "survives unwanted video commands");
    closesocket(s);

    {
        size_t from;
        { std::lock_guard g(lock); from = events.size(); }
        fernlight_test_music(r, 0);
        std::string seen;
        std::lock_guard g(lock);
        for (size_t i = from; i < events.size(); i++) {
            if (events[i].find("\"playing\":true") != std::string::npos) seen += "play ";
            else if (events[i].find("\"playing\":false") != std::string::npos) seen += "pause ";
            else if (events[i].find("test_paused") != std::string::npos) seen += "| ";
            else if (events[i].find("\"error\"") != std::string::npos) seen += "error ";
        }
        check(seen == "play pause | play pause ", "follows play, pause, resume and a dropout");
        if (seen != "play pause | play pause ") printf("      %s\n", seen.c_str());
    }

    {
        // Paused music: the audio has stopped and the phone says nothing for a while. We must not hang up.
        s = connect_to(port);
        ask(s, "GET /info");
        ask(s, "POST /feedback");
        fernlight_test_music(r, 0);
        { std::lock_guard g(lock); events.clear(); }
        Sleep(18000);
        check(!saw("disconnected") && ask(s, "GET /info").find("200 OK") != std::string::npos, "stays connected while music is paused");
        closesocket(s);
        check(wait_for("disconnected"), "notices when a paused phone leaves");
    }

    {
        std::vector<std::string> outputs;
        fernlight_list_outputs([](void *u, const char *id, const char *name) { ((std::vector<std::string> *)u)->push_back(id); (void)name; }, &outputs);
        printf("      %d speakers\n", (int)outputs.size());
        { std::lock_guard g(lock); events.clear(); }
        fernlight_set_volume(r, 0.5);
        if (!outputs.empty()) fernlight_set_output(r, outputs.back().c_str());
        fernlight_test_music(r, 0);
        check(!outputs.empty() && !saw("\"error\""), "plays on a chosen speaker");
        check(saw("\"test_volume\",\"value\":0.500000"), "music starts at the saved volume");
        fernlight_set_output(r, "{0.0.0.00000000}.{00000000-0000-0000-0000-000000000000}");
        fernlight_test_music(r, 0);
        check(!saw("\"error\""), "carries on when the chosen speaker is gone");
        fernlight_set_output(r, "");
        fernlight_set_volume(r, 1);
    }

    HWND window = CreateWindowExW(WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, L"static", L"engine test", WS_POPUP, -4000, 60, 500, 700,
                                  nullptr, nullptr, nullptr, nullptr);
    ShowWindow(window, SW_SHOWNOACTIVATE);  // off screen and never in front, so tests don't disturb anyone
    fernlight_set_window(r, window);
    struct Job { fernlight_receiver *r; int result; } job{r, 0};
    HANDLE thread = CreateThread(nullptr, 0, [](void *p) -> DWORD {
        auto *j = (Job *)p;
        j->result = fernlight_test_video(j->r, 1170, 2532, 45) | fernlight_test_video(j->r, 1920, 888, 45);
        return 0;
    }, &job, 0, nullptr);
    while (MsgWaitForMultipleObjects(1, &thread, FALSE, 30000, QS_ALLINPUT) == WAIT_OBJECT_0 + 1)
        for (MSG m; PeekMessageW(&m, nullptr, 0, 0, PM_REMOVE);) DispatchMessageW(&m);
    check(job.result == 0, "plays a test video");
    check(saw("\"width\":1170,\"height\":2532"), "reports the upright size");
    check(saw("\"width\":1920,\"height\":888"), "reports the sideways size without restarting");
    check(!saw("\"event\":\"error\""), "no media errors");

    // Destroy off this thread, as the app does, while the window keeps answering messages.
    thread = CreateThread(nullptr, 0, [](void *p) -> DWORD { fernlight_destroy((fernlight_receiver *)p); return 0; }, r, 0, nullptr);
    DWORD result, until = GetTickCount() + 10000;
    do {
        result = MsgWaitForMultipleObjects(1, &thread, FALSE, 500, QS_ALLINPUT);
        for (MSG m; PeekMessageW(&m, nullptr, 0, 0, PM_REMOVE);) DispatchMessageW(&m);
    } while (result != WAIT_OBJECT_0 && GetTickCount() < until);
    check(result == WAIT_OBJECT_0, "shuts down cleanly");
    check(connect_to(port) == INVALID_SOCKET, "closes its network port");

    // Starting again must give the same port, even while a phone still holds on to its old connection.
    auto start = [&](int &out) {
        { std::lock_guard g(lock); events.clear(); }
        fernlight_receiver *n = fernlight_create(&c, on_event, nullptr);
        out = -1;
        if (n && !fernlight_start(n)) for (auto &e : events) sscanf(e.c_str(), "{\"event\":\"ready\",\"port\":%d", &out);
        return n;
    };
    int second = 0, third = 0, fourth = 0;
    r = start(second);
    s = connect_to(second);
    ask(s, "GET /info");
    ask(s, "SET_PARAMETER rtsp://127.0.0.1/1", "Content-Type: text/parameters\r\nContent-Length: 15\r\n", "volume: -12.5\r\n");
    fernlight_destroy(r);  // the phone's end stays open
    r = start(third);
    SOCKET again = connect_to(third);
    ask(again, "GET /info");
    std::string volume = ask(again, "GET_PARAMETER rtsp://127.0.0.1/1", "Content-Type: text/parameters\r\nContent-Length: 8\r\n", "volume\r\n");
    check(volume.find("volume: -12.5") != std::string::npos, "remembers the phone's volume after a restart");
    closesocket(again);
    check(second == port && third == port, "keeps its port after a restart");
    if (second != port || third != port) printf("      ports %d, %d, %d\n", port, second, third);
    fernlight_receiver *other = start(fourth);
    check(fourth > 0 && fourth != third, "leaves a port alone that is already in use");
    fernlight_destroy(other);
    fernlight_destroy(r);
    closesocket(s);
    for (auto &e : events) if (e.find("\"pin\":") == std::string::npos) printf("      %s\n", e.c_str());
    printf("%d failed\n", failures);
    return failures != 0;
}
