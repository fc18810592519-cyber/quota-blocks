using System.Text.Json;

namespace QuotaBlocks;

/// <summary>
/// Builds a read-only milestone view from Codex's session index and rollout
/// JSONL files. Runtime labels are deliberately described as signals: another
/// app-server process cannot authoritatively see the desktop process's status.
/// </summary>
public static class CodexMilestoneService
{
    private const int MaxConversations = 7;
    private static readonly Dictionary<string, string> PathCache = new(StringComparer.OrdinalIgnoreCase);

    private sealed record IndexEntry(string id, string thread_name, DateTimeOffset updated_at);

    public static Task<MilestoneSnapshot> FetchAsync(CancellationToken cancellationToken) =>
        Task.Run(() => Fetch(cancellationToken), cancellationToken);

    private static MilestoneSnapshot Fetch(CancellationToken cancellationToken)
    {
        var codexHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        var indexPath = Path.Combine(codexHome, "session_index.jsonl");
        var sessionsPath = Path.Combine(codexHome, "sessions");
        if (!File.Exists(indexPath)) return new([], DateTimeOffset.Now, "找不到 Codex 会话索引");

        var latestById = new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);
        using (var stream = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream))
        {
            while (reader.ReadLine() is { } line)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var item = JsonSerializer.Deserialize<IndexEntry>(line);
                    if (item is not null && (!latestById.TryGetValue(item.id, out var old) || item.updated_at > old.updated_at))
                        latestById[item.id] = item;
                }
                catch (JsonException) { }
            }
        }

        var candidates = new List<(IndexEntry Entry, string Path, DateTime Updated)>();
        // A resumed thread keeps its rollout in the directory for the day it was
        // created. Select by the file's live write time instead of limiting the
        // search to recent directory names, or older resumed threads disappear.
        foreach (var path in Directory.EnumerateFiles(sessionsPath, "*.jsonl", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileNameWithoutExtension(path);
            if (name.Length < 36) continue;
            var id = name[^36..];
            if (!latestById.TryGetValue(id, out var entry))
                entry = new(id, "未命名 Codex 对话", File.GetLastWriteTimeUtc(path));
            candidates.Add((entry, path, File.GetLastWriteTimeUtc(path)));
            PathCache[id] = path;
        }

        var conversations = new List<ConversationMilestone>();
        foreach (var candidate in candidates.OrderByDescending(x => x.Updated).Take(MaxConversations * 3))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { conversations.Add(ParseRollout(candidate.Entry, candidate.Path, cancellationToken)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (JsonException) { }
            if (conversations.Count >= MaxConversations) break;
        }

        return new(conversations, DateTimeOffset.Now,
            conversations.Count == 0 ? "暂未读取到可展示的会话" : null);
    }

    private static string? FindRollout(string sessionsPath, string id)
    {
        if (PathCache.TryGetValue(id, out var cached) && File.Exists(cached)) return cached;
        try
        {
            var path = Directory.EnumerateFiles(sessionsPath, $"*{id}.jsonl", SearchOption.AllDirectories).FirstOrDefault();
            if (path is not null) PathCache[id] = path;
            return path;
        }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static ConversationMilestone ParseRollout(IndexEntry entry, string path, CancellationToken cancellationToken)
    {
        DateTimeOffset firstAt = entry.updated_at;
        DateTimeOffset turnAt = entry.updated_at;
        DateTimeOffset lastAt = entry.updated_at;
        var milestones = new List<MilestoneEntry>();
        var finalSeen = false;
        var failed = false;
        var discoveredTitle = entry.thread_name;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); }
            catch (JsonException) { continue; } // writer may still be appending the final line
            using (doc)
            {
            var root = doc.RootElement;
            if (!TryTimestamp(root, out var at)) continue;
            if (firstAt == entry.updated_at) firstAt = at;
            lastAt = at;
            var type = root.TryGetProperty("type", out var typeEl) ? typeEl.GetString() : null;
            if (!root.TryGetProperty("payload", out var payload)) continue;

            if (type == "turn_context")
            {
                turnAt = at;
                milestones.Clear();
                finalSeen = false;
                failed = false;
                continue;
            }

            if (type == "event_msg" && payload.TryGetProperty("type", out var eventType))
            {
                var kind = eventType.GetString();
                if (kind == "agent_message" && payload.TryGetProperty("phase", out var phase)
                    && phase.GetString() == "commentary" && payload.TryGetProperty("message", out var message))
                {
                    var eventText = CleanMilestone(message.GetString());
                    if (!string.IsNullOrWhiteSpace(eventText) && (milestones.Count == 0 || milestones[^1].Text != eventText))
                        milestones.Add(new(eventText, at, true));
                }
                else if (kind is "task_complete" or "turn_complete") finalSeen = true;
                else if (kind is "task_failed" or "turn_failed") failed = true;
            }

            if (discoveredTitle == "未命名 Codex 对话" && type == "response_item"
                && payload.TryGetProperty("type", out var messageType) && messageType.GetString() == "message"
                && payload.TryGetProperty("role", out var messageRole) && messageRole.GetString() == "user"
                && payload.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in content.EnumerateArray())
                {
                    if (part.TryGetProperty("text", out var userText))
                    {
                        var candidateTitle = Clean(userText.GetString());
                        if (UsableTitle(candidateTitle)) { discoveredTitle = candidateTitle; break; }
                    }
                }
            }

            if (type == "response_item" && payload.TryGetProperty("type", out var itemType)
                && itemType.GetString() == "message"
                && payload.TryGetProperty("role", out var role) && role.GetString() == "assistant"
                && payload.TryGetProperty("phase", out var itemPhase) && itemPhase.GetString() == "final")
                finalSeen = true;
            }
        }

        var age = DateTimeOffset.Now - lastAt;
        ConversationSignal signal;
        string text;
        string basis;
        if (lastAt > DateTimeOffset.UtcNow.AddSeconds(30))
        {
            signal = ConversationSignal.Unknown; text = "时间异常·待确认"; basis = "日志时间晚于本机时间，未作运行判断";
        }
        else if (failed)
        {
            signal = ConversationSignal.Failed; text = "执行失败"; basis = "会话记录报告失败";
        }
        else if (finalSeen)
        {
            signal = ConversationSignal.Completed; text = "已完成"; basis = "已出现最终回复";
        }
        else if (age <= TimeSpan.FromMinutes(2))
        {
            signal = ConversationSignal.Active; text = "近期推进·推断"; basis = "根据 2 分钟内的日志写入推断";
        }
        else if (age <= TimeSpan.FromMinutes(10))
        {
            signal = ConversationSignal.Recent; text = "刚有进展·推断"; basis = "根据 10 分钟内的日志写入推断";
        }
        else if (milestones.Count > 0)
        {
            signal = ConversationSignal.Stalled; text = "可能停滞·推断"; basis = "超过 10 分钟没有新日志，仅为推断";
        }
        else
        {
            signal = ConversationSignal.Unknown; text = "状态待确认"; basis = "没有足够的运行状态证据";
        }

        var visible = milestones.ToList();
        if (visible.Count > 0 && !finalSeen)
            visible[^1] = visible[^1] with { Completed = false };

        var progress = finalSeen ? 1d : Math.Clamp(0.18 + visible.Count * 0.15, 0.18, 0.82);
        return new(entry.id, CleanTitle(discoveredTitle), turnAt, lastAt, signal, text, basis,
            progress, visible, path);
    }

    private static bool TryTimestamp(JsonElement root, out DateTimeOffset value)
    {
        value = default;
        return root.TryGetProperty("timestamp", out var ts)
            && DateTimeOffset.TryParse(ts.GetString(), out value);
    }

    private static string CleanTitle(string text)
    {
        text = text.Trim();
        if (text.StartsWith("["))
        {
            var end = text.IndexOf(']');
            if (end >= 0 && end + 1 < text.Length) text = text[(end + 1)..].Trim();
        }
        return text.Length <= 28 ? text : text[..27] + "…";
    }

    private static bool UsableTitle(string text) => !string.IsNullOrWhiteSpace(text)
        && !text.StartsWith("<recommended_plugins", StringComparison.OrdinalIgnoreCase)
        && !text.StartsWith("# AGENTS", StringComparison.OrdinalIgnoreCase)
        && !text.StartsWith("<environment_context", StringComparison.OrdinalIgnoreCase)
        && !text.StartsWith("<image", StringComparison.OrdinalIgnoreCase);

    private static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var oneLine = string.Join(" ", text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()));
        return oneLine.Length <= 52 ? oneLine : oneLine[..51] + "…";
    }

    private static string CleanMilestone(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        return string.Join(" ", text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()));
    }
}
