#include "view_scale.h"

#include "imgui.h"
#include "imgui_internal.h"

namespace autoboot {

void MapQueuedMouse(const ViewScale& v, unsigned& lastId) {
    ImGuiContext& g = *ImGui::GetCurrentContext();
    for (ImGuiInputEvent& e : g.InputEventsQueue) {
        if (e.EventId <= lastId) continue;
        lastId = e.EventId;
        if (e.Type != ImGuiInputEventType_MousePos || e.MousePos.PosX == -FLT_MAX) continue;  // -FLT_MAX: mouse left
        e.MousePos.PosX = v.BufferX(e.MousePos.PosX);
        e.MousePos.PosY = v.BufferY(e.MousePos.PosY);
    }
}

}  // namespace autoboot
