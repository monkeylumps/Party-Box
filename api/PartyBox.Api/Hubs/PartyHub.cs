using Microsoft.AspNetCore.SignalR;

namespace PartyBox.Api.Hubs;

// Ticket #13: the real-time path the shared queue view connects to.
// Server-to-client method invoked on clients: QueueUpdated(QueueSnapshot snapshot).
// No client-to-server methods in the skeleton; feature tickets add them.
public class PartyHub : Hub
{
}
