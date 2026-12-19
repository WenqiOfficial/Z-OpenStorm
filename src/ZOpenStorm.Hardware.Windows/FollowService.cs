using System.Diagnostics;
using System.Runtime.Versioning;
using ZOpenStorm.Core;

namespace ZOpenStorm.Hardware.Windows;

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
        byte? sentBank = null, sentLevel = null;
        string output = "", audioState = "";
        (bool, string, string) previous = default;
        while (!token.IsCancellationRequested)
        {
            var now = clock.ElapsedMilliseconds;
            if (now >= nextCheck)
            {
                nextCheck = now + 1000;
                conflict = !session.Identity.Demo && DeviceCatalog.FireStormRunning();
                if (conflict) { sentBank = null; sentLevel = null; levelSent = bankSent = -1; }
                if (!conflict && load)
                {
                    try
                    {
                        var sample = session.SampleRecent();
                        if (sample.PState is { } pstate)
                        {
                            var bank = DeviceSession.OutputBank(pstate);
                            if (token.IsCancellationRequested) break;
                            if (bank != sentBank) session.RequestBank(bank);
                            sentBank = bank;
                            bankSent = bank;
                            output = bank == 0 ? "待机输出" : "负载输出";
                        }
                        else { output = "P-State 暂不可用"; sentBank = null; }
                    }
                    catch (Exception ex) { output = ex.Message; sentBank = null; bankSent = -1; }
                }
                if (audio && !conflict && !session.Identity.Demo && now >= audioRetry)
                {
                    try { endpoint.Bind(endpointId); bound = true; }
                    catch (Exception) { bound = false; audioState = "等待播放设备"; endpoint.Dispose(); }
                }
            }
            if (audio && !conflict && (bound || session.Identity.Demo) && now >= audioRetry && !token.IsCancellationRequested)
            {
                try
                {
                    var peak = session.Identity.Demo ? (Math.Sin(now / 550d) + 1) / 2 : endpoint.Read();
                    var level = DeviceSession.Envelope(peak);
                    if (level != sentLevel && session.TrySendEnvelope(level))
                    {
                        sentLevel = level;
                        levelSent = level;
                    }
                    audioState = "音乐跟随中";
                }
                catch (Exception ex)
                {
                    sentLevel = null;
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
