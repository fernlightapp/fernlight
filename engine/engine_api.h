// SPDX-License-Identifier: GPL-3.0-or-later
// C interface between the receiving engine and the app.
#pragma once
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define FERNLIGHT_API __declspec(dllexport)

typedef struct fernlight_receiver fernlight_receiver;

typedef struct {
    const char *name;        // shown on the iPhone, UTF-8
    const char *data_dir;    // existing folder for the key, device id, paired devices and log, UTF-8
    int32_t width, height;   // advertised screen
    int32_t fps;
    int32_t require_pin;
} fernlight_config;

// `json` is a UTF-8 object with an "event" member; `data` is only set for "cover".
// Called on engine threads. Copy what you need and return: never block, never call back into the engine.
typedef void (*fernlight_event_fn)(void *user, const char *json, const uint8_t *data, int32_t size);

// All functions returning int32_t give 0 on success. fernlight_last_error() explains a failure on the calling thread.
FERNLIGHT_API fernlight_receiver *fernlight_create(const fernlight_config *config, fernlight_event_fn on_event, void *user);
FERNLIGHT_API int32_t fernlight_start(fernlight_receiver *r);
FERNLIGHT_API void fernlight_set_window(fernlight_receiver *r, void *hwnd);  // call before the first video
// Shows the picture in a second window too, for programs like OBS to capture. NULL: no longer. When this returns, the previous
// window isn't used anymore. Never call it on the window's own thread.
FERNLIGHT_API void fernlight_set_clean_window(fernlight_receiver *r, void *hwnd);
FERNLIGHT_API uint64_t fernlight_clean_frames(fernlight_receiver *r);

FERNLIGHT_API void fernlight_disconnect(fernlight_receiver *r);              // ends the current session
FERNLIGHT_API void fernlight_destroy(fernlight_receiver *r);                 // blocks: don't call it on the window's thread
FERNLIGHT_API const char *fernlight_last_error(void);

FERNLIGHT_API uint64_t fernlight_video_frames(fernlight_receiver *r);  // shown since the picture started; 0 without one

// A small buffer for the picture and the sound: hides short hiccups, for a little more delay. Works while playing too.
FERNLIGHT_API void fernlight_set_smooth(fernlight_receiver *r, int32_t smooth);

// ---- recording ----
// Records the picture with its sound to "<base>.mp4" until `base` is NULL or mirroring stops. While the phone is being turned this
// uses more files; they're joined afterwards. Events: "recording" with on (and error), "joining", and "recorded" with the path
// (parts above 1: joining failed, the files are still separate).
FERNLIGHT_API void fernlight_record(fernlight_receiver *r, const char *base);
FERNLIGHT_API int32_t fernlight_screenshot(fernlight_receiver *r, const char *path);  // PNG. Blocks for a moment.

// ---- who may connect ----
// Events: "pin" shows a PIN, "refused" means new devices are switched off, and "takeover" means another device was
// turned away because one is connected already. fernlight_disconnect() makes room for it.
FERNLIGHT_API void fernlight_allow_new(fernlight_receiver *r, int32_t allow);     // whether unknown devices get a PIN
FERNLIGHT_API void fernlight_remember(fernlight_receiver *r, int32_t remember);   // whether the next one to enter it is kept
FERNLIGHT_API void fernlight_cancel_pin(fernlight_receiver *r);                   // the PIN on screen stops working
typedef void (*fernlight_output_fn)(void *user, const char *id, const char *name);
FERNLIGHT_API void fernlight_list_devices(fernlight_receiver *r, fernlight_output_fn on_device, void *user);  // calls back before it returns
FERNLIGHT_API void fernlight_forget_device(fernlight_receiver *r, const char *device_id);

// ---- sound ----
FERNLIGHT_API void fernlight_set_volume(fernlight_receiver *r, double volume);           // 0 to 1, on top of the phone's own volume
FERNLIGHT_API void fernlight_set_output(fernlight_receiver *r, const char *device_id);   // "" follows Windows' own choice
FERNLIGHT_API void fernlight_list_outputs(fernlight_output_fn on_output, void *user);    // calls back before it returns

// ---- media keys and Windows' Now Playing panel ----
typedef struct fernlight_media fernlight_media;
enum { FERNLIGHT_PLAY = 1, FERNLIGHT_PAUSE, FERNLIGHT_NEXT, FERNLIGHT_PREVIOUS };
typedef void (*fernlight_media_fn)(void *user, int32_t button);                  // called on a Windows thread
// Use these on the window's thread. NULL when Windows doesn't offer the panel; the others accept NULL.
FERNLIGHT_API fernlight_media *fernlight_media_create(void *hwnd, fernlight_media_fn on_button, void *user);
FERNLIGHT_API void fernlight_media_set(fernlight_media *m, int32_t state, const char *title, const char *artist, const char *album);  // 0 off, 1 paused, 2 playing
FERNLIGHT_API void fernlight_media_cover(fernlight_media *m, const uint8_t *data, int32_t size);  // JPEG or PNG; NULL for none
FERNLIGHT_API void fernlight_media_destroy(fernlight_media *m);

// Development only: plays a generated picture through the normal video path. Blocks until done.
FERNLIGHT_API int32_t fernlight_test_video(fernlight_receiver *r, int32_t width, int32_t height, int32_t frames);
// Development only: silent music through the normal audio path, with a pause in the middle and a dropout at the end.
FERNLIGHT_API int32_t fernlight_test_music(fernlight_receiver *r, int32_t tone);  // tone: a loud beep instead of silence

#ifdef __cplusplus
}
#endif
