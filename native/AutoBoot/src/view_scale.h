#pragma once
// The overlay lays out and draws in the swap chain's back-buffer pixels, while window messages (and the cursor) are in
// the window's client pixels. A game can render below its window's size (DS3 slot 2026-11-05: a 1920x1080 buffer in a
// 2560x1440 borderless window), so every point that crosses between the two goes through here. Header-only, so the
// offline test (test/view_scale_test.cpp) checks the same math.

namespace autoboot {

struct ViewScale {
    float clientW = 0, clientH = 0;  // GetClientRect
    float bufferW = 0, bufferH = 0;  // IDXGISwapChain::GetDesc BufferDesc

    bool Valid() const { return clientW > 0 && clientH > 0 && bufferW > 0 && bufferH > 0; }
    // Client -> back buffer (mouse positions fed to ImGui). Unchanged when either size is unknown.
    float BufferX(float x) const { return Valid() ? x * bufferW / clientW : x; }
    float BufferY(float y) const { return Valid() ? y * bufferH / clientH : y; }
    // Back buffer -> client (rectangles tested against window messages).
    float ClientX(float x) const { return Valid() ? x * clientW / bufferW : x; }
    float ClientY(float y) const { return Valid() ? y * clientH / bufferH : y; }
};

// Moves the mouse positions ImGui has queued since the last call (the Win32 backend's, in client pixels) into
// back-buffer pixels. Call after ImGui_ImplWin32_NewFrame and before ImGui::NewFrame; lastId remembers the newest event
// already moved, since ImGui can leave events queued for the next frame.
void MapQueuedMouse(const ViewScale& v, unsigned& lastId);

}  // namespace autoboot
