namespace HB.Chat;

/// <summary>옆 질문 (<see cref="SideAsks"/>): 방 확인 · 띄울 claude · 알림. 방의 실행 상태(Live)는 읽기만 한다.</summary>
public sealed partial class RoomHub : ISideAskRooms
{
    internal SideAsks SideAsks { get; }

    /// <summary>방마다 쓴 한도 어림.</summary>
    public UsageShares? Shares { get; init; }

    /// <summary>시험용: 옆 질문의 claude를 가짜로 (방 · 작업 폴더). 없으면 진짜.</summary>
    public Func<Room, string, ProcessSpec>? SideAskFactory { get; init; }

    /// <summary>옆 질문을 한다. id가 있으면 그 옆 질문에 이어서. 오류 문구(null이면 받음).</summary>
    public string? AskSide(string roomId, string? question, string? id)
    {
        question = question?.Trim() ?? "";
        if (question.Length == 0) return "물음을 적어 주세요.";
        if (question.Length > MaxPromptChars) return $"물음이 너무 길어요 ({question.Length:N0}자). {MaxPromptChars:N0}자까지예요.";
        if (store.Get(roomId) is not { } room) return "없는 방이에요.";
        if (room.DeletedAt is not null) return "휴지통에 있는 방이에요.";
        if (room.IsCodexConductor) return "Codex 방에서는 옆 질문을 할 수 없어요.";
        if (RoomPaths.WhyNotRunnable(options.Value, room, out var workspace) is { } blocked) return blocked;
        var prompt = string.IsNullOrEmpty(id) ? SideAsks.Prompt(question, IsBusy(roomId)) : SideAsks.FollowUp(question);
        // 방의 말과 같은 상한 (PreparePrompt) — 넘으면 CLI가 답하지 않고 멈춘다
        var bytes = System.Text.Encoding.UTF8.GetByteCount(ClaudeRunner.UserLine(prompt, Guid.Empty.ToString("D")));
        if (bytes > ClaudeRunner.MaxStdinLineBytes) return $"물음이 너무 길어요 ({bytes / 1024:N0}KB). {ClaudeRunner.MaxStdinLineBytes / 1024}KB까지예요.";
        if (!string.IsNullOrEmpty(id)) return Start(() => SideAsks.More(roomId, id, question, prompt));

        if (transcripts.Size(room.SessionId) is null)
            return room.ForkOf is null ? "아직 대화가 없어요. 먼저 한 번 말한 뒤 물어보세요." : "복제한 방은 한 번 말한 뒤부터 옆 질문을 할 수 있어요.";
        ProcessSpec spec;
        try
        {
            spec = SideAskFactory?.Invoke(room, workspace) ?? new ProcessSpec(options.Value.ResolveClaude(),
                ClaudeArgs.SideAsk(room.SessionId, Guid.NewGuid().ToString("D"), room.Model, room.Effort, SideAskFolders(room), [.. options.Value.ModelList]), workspace);
        }
        catch (ArgumentException ex) { return ex.Message; }
        return Start(() => SideAsks.Ask(roomId, room.SessionId, question, prompt, spec));

        string? Start(Func<string?> ask)
        {
            string? error;
            lock (_startGate) error = _startsHeld ? StartsHeldError : ask();
            if (error is not null || store.Get(roomId) is { DeletedAt: null }) return error;
            CloseSideAsk(roomId); // 위에서 방을 본 뒤 지워졌다 — 지우는 쪽은 저장한 뒤에 닫으니 둘 가운데 하나는 본다
            return "휴지통에 있는 방이에요.";
        }
    }

    /// <summary>방과 같은 첨부 폴더 (이어받은 방들의 것까지).</summary>
    private IReadOnlyList<string> SideAskFolders(Room room) =>
        [.. room.AttachFrom.Where(RoomStore.IsRoomId).Prepend(room.Id).Select(id => Attachments.Folder(options.Value.DataFolder, id)).Where(f => Attachments.WhyNotOpen(f) is null)];

    public Task StopSideAsk(string roomId, string? id) => SideAsks.StopAsync(roomId, id);

    /// <inheritdoc cref="SideAsks.Close"/>
    public void CloseSideAsk(string roomId, string? id = null) => SideAsks.Close(roomId, id);

    void ISideAskRooms.InRoom(string roomId, Func<LiveEvent?> change)
    {
        var live = _rooms.GetOrAdd(roomId, id => new Live(id, this));
        lock (live.Gate)
            if (change() is { } ev) Broadcast(live, ev);
    }

    Task<string?> ISideAskRooms.WhyNotResolved(Uri url, CancellationToken ct) => WebFetchResolveCheck(url, ct);
    void ISideAskRooms.SaveLimits(RateLimitEvent limits) => Limits?.SaveClaude(limits);
    void ISideAskRooms.Used(string sessionId, double use) => Shares?.Add(sessionId, use, DateTimeOffset.Now);
}
