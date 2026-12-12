using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher.Sync;

/// <summary>Never reuse a saved address/pairing code. Ask before each request and return aggregate
/// counts only. A name or other remote-controlled string must never become an AI instruction.</summary>
internal sealed partial class PhoneAssistant : IPhoneAssistant
{
    private const string Prompt = "允许这一次读取当前配对手机的存档数量和总大小，并发送给对话中的 AI 吗？不会发送存档名、手机地址或配对码。";
    private readonly Func<Task<bool>> _confirm;
    private int _request;

    public PhoneAssistant() : this(ConfirmOnUiAsync) { }
    internal PhoneAssistant(Func<Task<bool>> confirm) => _confirm = confirm;

    public bool Paired => ExtensionPacks.IsEnabled(ExtensionPacks.PhoneSync)
        && PhoneLink.CurrentInfo?.Protocol == 1 && !string.IsNullOrWhiteSpace(PhoneLink.Current?.Token);

    public async Task<string> ReadAsync(CancellationToken ct)
    {
        using var activity = ServiceLifetime.Phone.Enter();
        const string refused = "permission_denied";
        var client = PhoneLink.Current;
        if (!Paired || ct.IsCancellationRequested || client == null || Interlocked.Exchange(ref _request, 1) != 0)
            return refused;
        try
        {
            bool SameDevice() => !ct.IsCancellationRequested && Paired && ReferenceEquals(PhoneLink.Current, client);
            if (!await _confirm().ConfigureAwait(false) || !SameDevice()) return refused;
            return await Task.Run(() =>
            {
                if (!SameDevice()) return refused;
                var worlds = client.ListWorlds("").List;
                if (!SameDevice()) return refused;
                long bytes = worlds.Sum(world => Math.Max(0L, world.SizeBytes));
                return $"已配对手机默认存档目录：{worlds.Count} 个存档，共 {bytes} 字节。请在手机同步面板确认传输。";
            }, ct).ConfigureAwait(false);
        }
        catch (Exception) { return refused; } // No server error body, device details or sensitive data in chat.
        finally { Volatile.Write(ref _request, 0); }
    }
}
