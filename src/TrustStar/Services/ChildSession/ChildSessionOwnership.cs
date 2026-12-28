using System.IO;
using System.Text.Json;

namespace TrustStar.Services.ChildSession;

/// <summary>
/// 记录当前桌面分身是否由本程序创建。
/// Windows 只暴露一个全局子会话 ID，若只按它判断，会把其他工具创建的分身误当成自己的，
/// 既会在退出时卡住主程序，也可能在清理时注销别人的会话。这里只在连接前确认原本没有子会话、
/// 或磁盘上记录的分身仍存在时接管归属；归属写入磁盘，异常退出后下次启动仍能识别并清理残留。
/// </summary>
internal sealed class ChildSessionOwnership
{
    private readonly string _storePath;
    private readonly bool _enabled;
    private bool _awaitingNewSession;

    public uint? OwnedSessionId { get; private set; }

    public ChildSessionOwnership(bool enabled = true)
    {
        // 子实例运行在父实例创建的分身会话里，它看到的子会话 ID 不是“自己的分身子会话”。
        // 子实例不读写归属文件，避免它用 null 或自身会话 ID 覆盖/删除父实例的 ownership.json，
        // 否则父实例异常退出后无法识别并清理残留分身。
        _enabled = enabled;
        _storePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TrustStar",
            "ChildSession",
            "ownership.json");
        if (_enabled)
            Load();
    }

    public bool Owns(uint? sessionId) =>
        _enabled && sessionId.HasValue && OwnedSessionId == sessionId.Value;

    /// <summary>每次发起连接前调用：原本无会话才等待新会话，否则只承接之前由本程序留下且仍存在的归属。</summary>
    public void BeginConnection(uint? existingSessionId)
    {
        if (!_enabled)
            return;

        if (existingSessionId is null)
        {
            _awaitingNewSession = true;
            OwnedSessionId = null;
            TryDeleteStore();
            return;
        }

        _awaitingNewSession = false;
        if (OwnedSessionId != existingSessionId)
        {
            OwnedSessionId = null;
            TryDeleteStore();
        }
    }

    public void CancelConnection()
    {
        if (_enabled)
            _awaitingNewSession = false;
    }

    /// <summary>
    /// 同步系统当前的子会话：等待新会话时认领，已归属的会话保持不变。
    /// 单次查询返回 null 不删除归属，WTS 会话查询在切换/注销瞬间可能短暂失败；
    /// 只有确认当前存在另一个非本程序创建的会话时，才丢弃已经过期的本地归属。
    /// </summary>
    public void Update(uint? currentSessionId)
    {
        if (!_enabled || currentSessionId is null)
            return;

        if (_awaitingNewSession)
        {
            OwnedSessionId = currentSessionId.Value;
            _awaitingNewSession = false;
            Save();
            return;
        }

        if (OwnedSessionId == currentSessionId)
            return;

        if (OwnedSessionId is not null)
        {
            OwnedSessionId = null;
            TryDeleteStore();
        }
    }

    public void Release(uint? sessionId)
    {
        if (!_enabled)
            return;

        if (sessionId is { } id && OwnedSessionId != id)
            return;

        OwnedSessionId = null;
        _awaitingNewSession = false;
        TryDeleteStore();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_storePath))
                return;

            var json = File.ReadAllText(_storePath);
            var state = JsonSerializer.Deserialize<StoreState>(json);
            if (state?.SessionId is > 0)
                OwnedSessionId = state.SessionId;
            else
                TryDeleteStore();
        }
        catch
        {
            OwnedSessionId = null;
            TryDeleteStore();
        }
    }

    private void Save()
    {
        if (OwnedSessionId is not { } sessionId)
            return;

        try
        {
            var directory = Path.GetDirectoryName(_storePath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(_storePath, JsonSerializer.Serialize(new StoreState { SessionId = sessionId }));
        }
        catch
        {
            // 归属文件只是残留清理的辅助信息，写盘失败不应影响本次连接流程。
        }
    }

    private void TryDeleteStore()
    {
        try
        {
            if (File.Exists(_storePath))
                File.Delete(_storePath);
        }
        catch
        {
            // 删除失败时下次读取会按无效文件或过期会话自动清掉，不影响当前操作。
        }
    }

    private sealed class StoreState
    {
        public uint? SessionId { get; set; }
    }
}