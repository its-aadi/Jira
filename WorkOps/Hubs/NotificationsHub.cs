using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace WorkOps.Hubs;

[Authorize]
public sealed class NotificationsHub : Hub
{
}
