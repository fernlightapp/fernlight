// SPDX-License-Identifier: GPL-3.0-or-later
// Windows features around the music: the keyboard's media keys with the Now Playing panel, and the list of speakers.
#include "engine_api.h"

#include <windows.h>
#include <mmdeviceapi.h>
#include <propsys.h>
#include <roapi.h>
#include <shcore.h>
#include <shlwapi.h>
#include <systemmediatransportcontrolsinterop.h>
#include <windows.media.h>
#include <windows.storage.streams.h>
#include <winstring.h>
#include <wrl/client.h>
#include <atomic>
#include <mutex>
#include <string>

using Microsoft::WRL::ComPtr;
using namespace ABI::Windows::Media;
using namespace ABI::Windows::Storage::Streams;

namespace {
std::wstring wide(const char *s) {
    if (!s || !*s) return L"";
    int n = MultiByteToWideChar(CP_UTF8, 0, s, -1, nullptr, 0);
    std::wstring w(n > 0 ? n - 1 : 0, L'\0');
    if (n > 1) MultiByteToWideChar(CP_UTF8, 0, s, -1, w.data(), n);
    return w;
}

std::string narrow(const wchar_t *s) {
    int n = s ? WideCharToMultiByte(CP_UTF8, 0, s, -1, nullptr, 0, nullptr, nullptr) : 0;
    std::string out(n > 0 ? n - 1 : 0, '\0');
    if (n > 1) WideCharToMultiByte(CP_UTF8, 0, s, -1, out.data(), n, nullptr, nullptr);
    return out;
}

struct WinString {
    HSTRING h = nullptr;
    explicit WinString(const std::wstring &s) { WindowsCreateString(s.c_str(), (UINT32)s.size(), &h); }
    ~WinString() { WindowsDeleteString(h); }
    WinString(const WinString &) = delete;
};

using ButtonHandler = ABI::Windows::Foundation::ITypedEventHandler<SystemMediaTransportControls *,
                                                                   SystemMediaTransportControlsButtonPressedEventArgs *>;

// Passes button presses on until it is closed. Windows calls it on its own threads.
class Buttons final : public ButtonHandler {
public:
    Buttons(fernlight_media_fn fn, void *user) : fn_(fn), user_(user) {}
    void close() {
        std::lock_guard g(lock_);
        fn_ = nullptr;
    }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void **out) override {
        if (id == __uuidof(IUnknown) || id == IID_IAgileObject || id == __uuidof(ButtonHandler)) {
            *out = static_cast<ButtonHandler *>(this);
            AddRef();
            return S_OK;
        }
        *out = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++refs_; }
    ULONG STDMETHODCALLTYPE Release() override {
        ULONG left = --refs_;
        if (!left) delete this;
        return left;
    }
    HRESULT STDMETHODCALLTYPE Invoke(ISystemMediaTransportControls *, ISystemMediaTransportControlsButtonPressedEventArgs *e) override {
        SystemMediaTransportControlsButton b;
        if (!e || FAILED(e->get_Button(&b))) return S_OK;
        int32_t button = b == SystemMediaTransportControlsButton_Play ? FERNLIGHT_PLAY
                       : b == SystemMediaTransportControlsButton_Pause ? FERNLIGHT_PAUSE
                       : b == SystemMediaTransportControlsButton_Next ? FERNLIGHT_NEXT
                       : b == SystemMediaTransportControlsButton_Previous ? FERNLIGHT_PREVIOUS : 0;
        std::lock_guard g(lock_);
        if (button && fn_) fn_(user_, button);
        return S_OK;
    }

private:
    virtual ~Buttons() = default;
    std::atomic<ULONG> refs_{1};
    std::mutex lock_;
    fernlight_media_fn fn_;
    void *user_;
};
}  // namespace

struct fernlight_media {
    ComPtr<ISystemMediaTransportControls> controls;
    ComPtr<ISystemMediaTransportControlsDisplayUpdater> display;
    Buttons *buttons = nullptr;
    EventRegistrationToken token{};
};

fernlight_media *fernlight_media_create(void *hwnd, fernlight_media_fn on_button, void *user) {
    ComPtr<ISystemMediaTransportControlsInterop> interop;
    WinString name(L"Windows.Media.SystemMediaTransportControls");
    if (FAILED(RoGetActivationFactory(name.h, __uuidof(ISystemMediaTransportControlsInterop), (void **)interop.GetAddressOf())))
        return nullptr;
    auto *m = new fernlight_media;
    if (FAILED(interop->GetForWindow((HWND)hwnd, __uuidof(ISystemMediaTransportControls), (void **)m->controls.GetAddressOf())) ||
        FAILED(m->controls->get_DisplayUpdater(m->display.GetAddressOf()))) {
        delete m;
        return nullptr;
    }
    m->buttons = new Buttons(on_button, user);
    m->controls->add_ButtonPressed(m->buttons, &m->token);
    m->controls->put_IsPlayEnabled(TRUE);
    m->controls->put_IsPauseEnabled(TRUE);
    m->controls->put_IsNextEnabled(TRUE);
    m->controls->put_IsPreviousEnabled(TRUE);
    m->controls->put_IsEnabled(FALSE);
    return m;
}

void fernlight_media_set(fernlight_media *m, int32_t state, const char *title, const char *artist, const char *album) {
    if (!m) return;
    m->controls->put_IsEnabled(state != 0);
    if (!state) {
        m->display->ClearAll();
        m->display->Update();
        return;
    }
    m->controls->put_PlaybackStatus(state == 2 ? MediaPlaybackStatus_Playing : MediaPlaybackStatus_Paused);
    m->display->put_Type(MediaPlaybackType_Music);
    ComPtr<IMusicDisplayProperties> music;
    if (SUCCEEDED(m->display->get_MusicProperties(music.GetAddressOf()))) {
        WinString t(wide(title)), a(wide(artist)), l(wide(album));
        music->put_Title(t.h);
        music->put_Artist(a.h);
        ComPtr<IMusicDisplayProperties2> more;
        if (SUCCEEDED(music.As(&more))) more->put_AlbumTitle(l.h);
    }
    m->display->Update();
}

void fernlight_media_cover(fernlight_media *m, const uint8_t *data, int32_t size) {
    if (!m) return;
    ComPtr<IRandomAccessStreamReference> picture;
    if (data && size > 0) {
        ComPtr<IStream> memory;
        memory.Attach(SHCreateMemStream(data, (UINT)size));
        ComPtr<IRandomAccessStream> stream;
        ComPtr<IRandomAccessStreamReferenceStatics> factory;
        WinString name(L"Windows.Storage.Streams.RandomAccessStreamReference");
        if (!memory ||
            FAILED(CreateRandomAccessStreamOverStream(memory.Get(), BSOS_DEFAULT, __uuidof(IRandomAccessStream), (void **)stream.GetAddressOf())) ||
            FAILED(RoGetActivationFactory(name.h, __uuidof(IRandomAccessStreamReferenceStatics), (void **)factory.GetAddressOf())) ||
            FAILED(factory->CreateFromStream(stream.Get(), picture.GetAddressOf())))
            return;
    }
    m->display->put_Thumbnail(picture.Get());
    m->display->Update();
}

void fernlight_media_destroy(fernlight_media *m) {
    if (!m) return;
    m->buttons->close();
    m->controls->remove_ButtonPressed(m->token);
    m->controls->put_IsEnabled(FALSE);
    m->buttons->Release();
    delete m;
}

void fernlight_list_outputs(fernlight_output_fn on_output, void *user) {
    HRESULT com = CoInitializeEx(nullptr, COINIT_MULTITHREADED);  // fails harmlessly if this thread already has COM
    {
        ComPtr<IMMDeviceEnumerator> all;
        ComPtr<IMMDeviceCollection> list;
        UINT count = 0;
        if (SUCCEEDED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, __uuidof(IMMDeviceEnumerator), (void **)all.GetAddressOf())) &&
            SUCCEEDED(all->EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, list.GetAddressOf())))
            list->GetCount(&count);
        const PROPERTYKEY friendly_name = {{0xa45c254e, 0xdf1c, 0x4efd, {0x80, 0x20, 0x67, 0xd1, 0x46, 0xa8, 0x50, 0xe0}}, 14};
        for (UINT i = 0; i < count; i++) {
            ComPtr<IMMDevice> device;
            ComPtr<IPropertyStore> store;
            LPWSTR id = nullptr;
            PROPVARIANT name;
            PropVariantInit(&name);
            if (SUCCEEDED(list->Item(i, device.GetAddressOf())) && SUCCEEDED(device->GetId(&id)) &&
                SUCCEEDED(device->OpenPropertyStore(STGM_READ, store.GetAddressOf())) &&
                SUCCEEDED(store->GetValue(friendly_name, &name)) && name.vt == VT_LPWSTR)
                on_output(user, narrow(id).c_str(), narrow(name.pwszVal).c_str());
            PropVariantClear(&name);
            CoTaskMemFree(id);
        }
    }
    if (SUCCEEDED(com)) CoUninitialize();
}
