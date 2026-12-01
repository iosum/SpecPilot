using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>
/// FFmpeg 長錄音處理管線：
/// 1. ffprobe 量測總時長
/// 2. ffmpeg 轉成「單聲道 16kHz 32kbps MP3」大幅瘦身（語音辨識品質不變，檔案常縮小 70% 以上）
/// 3. ffmpeg silencedetect 找出停頓 >= 0.4 秒的靜音點
/// 4. 每 N 分鐘找最近的靜音點下刀（避免把人講到一半的詞硬生生切斷），用 -c copy 瞬間切段
/// </summary>
public sealed partial class AudioSlicer
{
    [GeneratedRegex(@"silence_start:\s*([0-9.]+)")]
    private static partial Regex SilenceStartRegex();

    [GeneratedRegex(@"silence_end:\s*([0-9.]+)")]
    private static partial Regex SilenceEndRegex();

    public sealed record PreparedSlice(AudioSliceDetail Detail, byte[] Bytes);
    public sealed record SliceOutput(AudioSlicePlan Plan, List<PreparedSlice> Slices);

    public async Task<double> GetDurationSecondsAsync(byte[] audioBytes, string extension = ".mp3", CancellationToken ct = default)
    {
        var tempDir = Directory.CreateTempSubdirectory("specpilot_probe_");
        try
        {
            var inputPath = Path.Combine(tempDir.FullName, "input" + extension);
            await File.WriteAllBytesAsync(inputPath, audioBytes, ct);
            return await ProbeDurationAsync(inputPath, ct);
        }
        finally
        {
            try { tempDir.Delete(recursive: true); } catch { }
        }
    }

    public async Task<SliceOutput> CompressAndSliceAsync(
        byte[] audioBytes,
        string extension = ".mp3",
        int targetSliceSeconds = 300,
        int searchWindowSeconds = 45,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var tempDir = Directory.CreateTempSubdirectory("specpilot_slice_");
        try
        {
            var inputPath = Path.Combine(tempDir.FullName, "input" + extension);
            var compressedPath = Path.Combine(tempDir.FullName, "speech_mono.mp3");
            await File.WriteAllBytesAsync(inputPath, audioBytes, ct);

            // ① 壓縮成專為語音辨識最佳化的單聲道 16kHz 32kbps MP3
            await RunProcessAsync("ffmpeg", $"-y -loglevel error -i \"{inputPath}\" -ac 1 -ar 16000 -b:a 32k \"{compressedPath}\"", ct);
            var compressedBytes = new FileInfo(compressedPath).Length;
            var duration = await ProbeDurationAsync(compressedPath, ct);

            // ② 用 silencedetect 偵測自然停頓點（音量 < -35dB 且持續 >= 0.4 秒）
            var silences = await DetectSilenceMidpointsAsync(compressedPath, ct);

            // ③ 計算每一段的最佳切點（優先切在離目標時間最近的靜音點）
            var ranges = ComputeSliceBoundaries(duration, silences, targetSliceSeconds, searchWindowSeconds);

            // ④ 依切點用 -c copy 瞬間切出每段 MP3（免重新編碼，毫秒級）
            var prepared = new List<PreparedSlice>(ranges.Count);
            for (var i = 0; i < ranges.Count; i++)
            {
                var (start, end, reason) = ranges[i];
                var slicePath = Path.Combine(tempDir.FullName, $"slice_{i + 1:00}.mp3");
                var startStr = start.ToString("0.00", CultureInfo.InvariantCulture);
                var endStr = end.ToString("0.00", CultureInfo.InvariantCulture);
                await RunProcessAsync("ffmpeg", $"-y -loglevel error -ss {startStr} -to {endStr} -i \"{compressedPath}\" -c copy \"{slicePath}\"", ct);

                var bytes = await File.ReadAllBytesAsync(slicePath, ct);
                var detail = new AudioSliceDetail(i + 1, start, end, bytes.Length, reason);
                prepared.Add(new PreparedSlice(detail, bytes));
            }
            sw.Stop();

            var plan = new AudioSlicePlan(
                TotalDurationSeconds: duration,
                OriginalBytes: audioBytes.Length,
                CompressedBytes: compressedBytes,
                SilencePointsDetected: silences.Count,
                FfmpegElapsed: sw.Elapsed,
                Slices: prepared.Select(p => p.Detail).ToList());
            return new SliceOutput(plan, prepared);
        }
        finally
        {
            try { tempDir.Delete(recursive: true); } catch { }
        }
    }

    private static async Task<double> ProbeDurationAsync(string path, CancellationToken ct)
    {
        var (stdout, _) = await RunProcessAsync("ffprobe",
            $"-v error -show_entries format=duration -of default=noprint_wrappers=1:nokey=1 \"{path}\"", ct);
        return double.TryParse(stdout.Trim(), CultureInfo.InvariantCulture, out var sec) ? sec : 0;
    }

    private static async Task<List<double>> DetectSilenceMidpointsAsync(string path, CancellationToken ct)
    {
        // silencedetect 的結果寫在 stderr
        var (_, stderr) = await RunProcessAsync("ffmpeg",
            $"-i \"{path}\" -af silencedetect=noise=-35dB:d=0.4 -f null -", ct);

        var midpoints = new List<double>();
        double? pendingStart = null;
        foreach (var line in stderr.Split('\n'))
        {
            var mStart = SilenceStartRegex().Match(line);
            if (mStart.Success && double.TryParse(mStart.Groups[1].Value, CultureInfo.InvariantCulture, out var st))
            {
                pendingStart = st;
                continue;
            }
            var mEnd = SilenceEndRegex().Match(line);
            if (mEnd.Success && pendingStart is not null && double.TryParse(mEnd.Groups[1].Value, CultureInfo.InvariantCulture, out var en))
            {
                midpoints.Add((pendingStart.Value + en) / 2.0);
                pendingStart = null;
            }
        }
        return midpoints;
    }

    /// <summary>
    /// 在每個 targetSliceSeconds 附近 ±searchWindowSeconds 範圍內尋找最近的靜音中點；
    /// 找得到就切在靜音處，避免把單字腰斬。
    /// </summary>
    public static List<(double Start, double End, string CutReason)> ComputeSliceBoundaries(
        double totalDuration,
        IReadOnlyList<double> silenceMidpoints,
        int targetSliceSeconds = 300,
        int searchWindowSeconds = 45)
    {
        var result = new List<(double, double, string)>();
        if (totalDuration <= 0) return result;

        double cursor = 0;
        while (cursor < totalDuration)
        {
            var remaining = totalDuration - cursor;
            // 剩餘時間如果不超過目標長度的 1.2 倍，直接收到結尾，避免最後多出一個只有 10 秒的碎段
            if (remaining <= targetSliceSeconds * 1.2)
            {
                result.Add((cursor, totalDuration, "結尾段"));
                break;
            }

            var target = cursor + targetSliceSeconds;
            var minCut = Math.Max(cursor + 30, target - searchWindowSeconds);
            var maxCut = Math.Min(totalDuration - 20, target + searchWindowSeconds);

            var bestSilence = silenceMidpoints
                .Where(t => t >= minCut && t <= maxCut)
                .OrderBy(t => Math.Abs(t - target))
                .FirstOrDefault();

            if (bestSilence > 0)
            {
                result.Add((cursor, bestSilence, $"靜音點切分（{TranscriptSegment.FormatSeconds(bestSilence)}）"));
                cursor = bestSilence;
            }
            else
            {
                result.Add((cursor, target, "無靜音停頓・固定時間切分"));
                cursor = target;
            }
        }
        return result;
    }

    private static async Task<(string StdOut, string StdErr)> RunProcessAsync(string fileName, string arguments, CancellationToken ct)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            }
        };

        proc.Start();
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        var stdout = await outTask;
        var stderr = await errTask;

        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"{fileName} 執行失敗（exit {proc.ExitCode}）：{stderr}");
        return (stdout, stderr);
    }
}
