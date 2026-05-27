
namespace LocalLlmConsole.Services;

public static class GpuStatusService
{
    public static async Task<string> SummaryAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var psi = new ProcessStartInfo(HostExecutableResolver.NvidiaSmiExe())
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("--query-gpu=index,name,utilization.gpu,temperature.gpu,memory.used,memory.total");
            psi.ArgumentList.Add("--format=csv,noheader,nounits");
            using var process = Process.Start(psi);
            if (process is null) return "Unavailable";
            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            try
            {
                await process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);
            }
            catch (TimeoutException)
            {
                TryKillProcessTree(process);
                return "Unavailable";
            }
            var output = await outputTask;
            if (process.ExitCode != 0) return "Unavailable";
            var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(FormatNvidiaSmiCsvLine)
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .Take(4)
                .ToArray();
            return lines.Length == 0 ? "Unavailable" : string.Join(Environment.NewLine, lines);
        }
        catch
        {
            return "Unavailable";
        }
    }

    public static string FormatNvidiaSmiCsvLine(string line)
    {
        var parts = line.Split(',').Select(part => part.Trim()).ToArray();
        if (parts.Length < 6) return "";
        var index = parts[0];
        var utilization = parts[2];
        var temperature = parts[3];
        var used = double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var usedMb) ? usedMb / 1024 : 0;
        var total = double.TryParse(parts[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var totalMb) ? totalMb / 1024 : 0;
        var memory = total > 0 ? $"{used:0.0}/{total:0.0} GiB" : $"{parts[4]}/{parts[5]} MiB";
        return $"GPU {index}: {utilization}% | {temperature}C | {memory}";
    }

    public static string FormatIntelArcStatus(string? syclLsLine, string? freqMhz)
    {
        if (string.IsNullOrWhiteSpace(syclLsLine))
            return "Intel Arc GPU";

        // sycl-ls line format: "[level_zero:gpu:0] Intel(R) Arc(TM) Graphics [...]"
        var name = "Intel Arc GPU";
        var afterBracket = syclLsLine.IndexOf(']');
        if (afterBracket >= 0 && afterBracket + 1 < syclLsLine.Length)
        {
            var parsed = syclLsLine[(afterBracket + 1)..].Trim();
            var secondBracket = parsed.IndexOf('[');
            if (secondBracket > 0) parsed = parsed[..secondBracket].Trim();
            if (!string.IsNullOrWhiteSpace(parsed)) name = parsed;
        }
        return string.IsNullOrWhiteSpace(freqMhz) ? name : $"{name} — {freqMhz} MHz";
    }

    public static async Task<string> IntelArcSummaryAsync(string wslExe, string wslDistro, CancellationToken cancellationToken = default)
    {
        try
        {
            // Primary: sycl-ls for device name
            var syclLsLine = await RunWslCommandAsync(
                wslExe, wslDistro,
                "sycl-ls 2>/dev/null | grep -i 'level_zero' | head -n 1",
                cancellationToken);

            // Secondary (best-effort): current GPU frequency from sysfs
            var freqMhz = await RunWslCommandAsync(
                wslExe, wslDistro,
                "cat /sys/class/drm/card*/gt/gt0/rps_cur_freq_mhz 2>/dev/null | head -n 1",
                cancellationToken);

            if (string.IsNullOrWhiteSpace(syclLsLine) && string.IsNullOrWhiteSpace(freqMhz))
                return "Unavailable";

            return FormatIntelArcStatus(syclLsLine?.Trim(), freqMhz?.Trim());
        }
        catch
        {
            return "Unavailable";
        }
    }

    private static async Task<string?> RunWslCommandAsync(string wslExe, string wslDistro, string bashScript, CancellationToken cancellationToken)
    {
        try
        {
            var psi = new ProcessStartInfo(wslExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add(wslDistro);
            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add("bash");
            psi.ArgumentList.Add("-lc");
            psi.ArgumentList.Add(bashScript);
            using var process = Process.Start(psi);
            if (process is null) return null;
            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            try { await process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(3), cancellationToken); }
            catch (TimeoutException) { TryKillProcessTree(process); return null; }
            return await outputTask;
        }
        catch { return null; }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch
        {
        }
    }
}

