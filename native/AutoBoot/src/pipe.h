#pragma once
#include <string>
#include <vector>

namespace autoboot {

// The link to the Collection launcher: \\.\pipe\DSCollection.Overlay, one message per line,
// fields separated by tabs (protocol in docs/research/overlay.md). The launcher is the server;
// this side connects in the background, reconnects when the launcher restarts, and never blocks
// the caller.
namespace pipe {

void Start(const std::wstring& name);
bool Connected();
void Send(const std::vector<std::string>& fields);  // dropped while not connected
std::vector<std::vector<std::string>> Receive();    // messages since the last call
// Called once per new connection, so the overlay can say hello and resend its state.
void OnConnect(void (*callback)());

// Tabs and line breaks cannot be sent inside a field; they become spaces.
std::string Clean(const std::string& field);

}  // namespace pipe
}  // namespace autoboot
