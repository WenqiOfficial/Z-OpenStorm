using System.Diagnostics;
using System.Runtime.Versioning;
using ZOpenStorm.Core;

namespace ZOpenStorm.Hardware.Windows;

// One instance per explicit start. A failed A2 confirmation is never an instruction
// to retry on the next timer tick. Audio can recover independently.
internal sealed class FollowOutputs(DeviceSession session)
{
    public byte? Bank { get; private set; }
    public byte? Level { get; private set; }
    private string? failedSelection;

    public void ResetLoad() => Bank = null;
    public void ResetAudio() => Level = null;

    public string UpdateLoad(int? pstate)
    {
        if (failedSelection != null) return failedSelection;
        if (pstate is not (>= 0 and <= 15))
        {
            ResetLoad();
            return "P-State 暂不可用";
        }
        var bank = DeviceSession.OutputBank(pstate.Value);
        if (Bank != bank)
        {
            try { session.RequestBank(bank); }
            catch (Exception error)
            {
                ResetLoad();
                return failedSelection = $"负载跟随已暂停，请重新开启 · {error.Message}";
            }
            Bank = bank;
        }
        return bank == 0 ? "待机输出" : "负载输出";
    }

    public bool UpdateAudio(double peak)
    {
        var level = DeviceSession.Envelope(peak);
        if (level == Level) return true;
        Level = null;
        if (!session.TrySendEnvelope(level)) return false;
        Level = level;
        return true;
    }
}

[SupportedOSPlatform("windows")]
public sealed class FollowService : IAsyncDisposable
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly Task loop;
    private volatile string status = "";
    private volatile int levelSent = -1;
    private volatile int bankSent = -1;
    public byte? Level => levelSent is int value and >= 0 ? (byte)value : null;
    public byte? Bank => bankSent is int value and >= 0 ? (byte)value : null;
    public string Status => status;
    public FollowService(DeviceSession session, bool load, bool audio, string? endpointId = null)
    {
        if (!load && !audio) throw new ArgumentException("请选择跟随模式。");
        loop = Task.Factory.StartNew(() => Run(session, load, audio, endpointId, cancellation.Token),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }
    private void Run(DeviceSession session, bool load, bool audio, string? endpointId, CancellationToken token)
    {
        using var endpoint = new AudioEndpoint();
        var clock = Stopwatch.StartNew();
        long nextCheck = 0, audioRetry = 0;
        bool conflict = false, bound = false;
        var outputs = new FollowOutputs(session);
        string output = "", audioState = "";
        (bool, string, string) previous = default;
        while (!token.IsCancellationRequested)
        {
            var now = clock.ElapsedMilliseconds;
            if (now >= nextCheck)
            {
                nextCheck = now + 1000;
                conflict = !session.Identity.Demo && DeviceCatalog.FireStormRunning();
                if (conflict) { outputs.ResetLoad(); outputs.ResetAudio(); levelSent = bankSent = -1; }
                if (!conflict && load)
                {
                    try
                    {
                        var sample = session.SampleRecent();
                        if (token.IsCancellationRequested) break;
                        output = outputs.UpdateLoad(sample.IsStale(DateTimeOffset.UtcNow) ? null : sample.PState);
                        bankSent = outputs.Bank is byte bank ? bank : -1;
                    }
                    catch (Exception ex) { output = ex.Message; outputs.ResetLoad(); bankSent = -1; }
                }
                if (audio && !conflict && !session.Identity.Demo && now >= audioRetry)
                {
                    try { endpoint.Bind(endpointId); bound = true; }
                    catch (Exception)
                    {
                        bound = false;
                        outputs.ResetAudio();
                        levelSent = -1;
                        audioState = "等待播放设备";
                        endpoint.Dispose();
                    }
                }
            }
            if (audio && !conflict && (bound || session.Identity.Demo) && now >= audioRetry && !token.IsCancellationRequested)
            {
                try
                {
                    var peak = session.Identity.Demo ? (Math.Sin(now / 550d) + 1) / 2 : endpoint.Read();
                    audioState = outputs.UpdateAudio(peak) ? "音乐跟随中" : "设备忙或等待恢复";
                    levelSent = outputs.Level is byte level ? level : -1;
                }
                catch (Exception ex)
                {
                    outputs.ResetAudio();
                    levelSent = -1;
                    audioState = ex.Message;
                    audioRetry = now + 1000;
                    bound = false;
                    endpoint.Dispose();
                }
            }
            if (previous != (conflict, output, audioState))
            {
                previous = (conflict, output, audioState);
                status = conflict ? "FireStorm 正在运行，跟随已暂停" : output.Length == 0 ? audioState :
                    audioState.Length == 0 ? output : $"{output} · {audioState}";
            }
            if (token.WaitHandle.WaitOne(audio && !conflict && (bound || session.Identity.Demo) ? 20 : 1000)) break;
        }
    }
    public async ValueTask DisposeAsync()
    {
        cancellation.Cancel();
        try { await loop.ConfigureAwait(false); }
        finally { cancellation.Dispose(); }
    }
}
