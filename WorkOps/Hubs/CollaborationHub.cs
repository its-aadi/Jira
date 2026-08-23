using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using WorkOps.Models;
using WorkOps.Services;

namespace WorkOps.Hubs;

[Authorize]
public sealed class CollaborationHub : Hub
{
    private static readonly ConcurrentDictionary<string, ConcurrentDictionary<int, PresenceUser>> IssuePresence = new();
    private static readonly ConcurrentDictionary<string, IssueEditLockInfo> FieldLocks = new();

    public async Task JoinIssue(int issueId)
    {
        var userId = GetUserId();
        if (userId is null) return;

        var group = IssueGroup(issueId);
        await Groups.AddToGroupAsync(Context.ConnectionId, group);

        var map = IssuePresence.GetOrAdd(group, _ => new ConcurrentDictionary<int, PresenceUser>());
        map[userId.Value] = new PresenceUser(userId.Value, Context.User?.Identity?.Name ?? "User", Context.ConnectionId);
        await BroadcastPresence(issueId);
    }

    public async Task LeaveIssue(int issueId)
    {
        var userId = GetUserId();
        var group = IssueGroup(issueId);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, group);
        if (userId is not null && IssuePresence.TryGetValue(group, out var map))
        {
            map.TryRemove(userId.Value, out _);
        }
        await BroadcastPresence(issueId);
    }

    public async Task BeginEditing(int issueId, string field)
    {
        var userId = GetUserId();
        if (userId is null) return;

        var key = LockKey(issueId, field);
        var lockInfo = new IssueEditLockInfo
        {
            IssueId = issueId,
            FieldName = field,
            UserId = userId.Value,
            UserDisplayName = Context.User?.Identity?.Name ?? "User",
            ExpiresUtc = DateTime.UtcNow.AddSeconds(30)
        };
        FieldLocks.AddOrUpdate(key, lockInfo, (_, existing) =>
            existing.UserId == userId.Value ? lockInfo : existing);

        await Clients.Group(IssueGroup(issueId)).SendAsync("fieldLockChanged", FieldLocks.GetValueOrDefault(key));
    }

    public async Task EndEditing(int issueId, string field)
    {
        var userId = GetUserId();
        if (userId is null) return;

        var key = LockKey(issueId, field);
        if (FieldLocks.TryGetValue(key, out var existing) && existing.UserId == userId.Value)
        {
            FieldLocks.TryRemove(key, out _);
        }
        await Clients.Group(IssueGroup(issueId)).SendAsync("fieldLockChanged", null);
    }

    public async Task SendYjsUpdate(int issueId, byte[] update)
    {
        await Clients.OthersInGroup(IssueGroup(issueId)).SendAsync("yjsUpdate", update);
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        foreach (var kvp in IssuePresence)
        {
            var removed = kvp.Value.Values.FirstOrDefault(v => v.ConnectionId == Context.ConnectionId);
            if (removed is not null)
            {
                kvp.Value.TryRemove(removed.UserId, out _);
                if (int.TryParse(kvp.Key.Replace("issue:", ""), out var issueId))
                {
                    await BroadcastPresence(issueId);
                }
            }
        }
        await base.OnDisconnectedAsync(exception);
    }

    private int? GetUserId()
    {
        var raw = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        return int.TryParse(raw, out var id) && id > 0 ? id : null;
    }

    private static string IssueGroup(int issueId) => $"issue:{issueId}";
    private static string LockKey(int issueId, string field) => $"{issueId}:{field}";

    private async Task BroadcastPresence(int issueId)
    {
        var group = IssueGroup(issueId);
        var users = IssuePresence.TryGetValue(group, out var map)
            ? map.Values.Select(v => new { v.UserId, v.DisplayName }).ToList()
            : [];
        await Clients.Group(group).SendAsync("presenceUpdated", users);
    }

    private sealed record PresenceUser(int UserId, string DisplayName, string ConnectionId);
}
