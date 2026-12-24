using System.Runtime.InteropServices;
using System.Text.Json;

namespace FxLink.IntegrationTests.Support;

// Numbers from a load test, written next to the machine that produced them: a throughput figure means nothing without
// the cores, the runtime and the versions of the broker and the database it was measured against.
//
// Written to FXLINK_LOAD_RESULTS (a directory) when it is set, and to a load-results folder next to the test assembly
// otherwise, one JSON file per scenario.
public static class LoadReport
{
    public static async Task WriteAsync(string scenario, IDictionary<string, object> parameters,
        IDictionary<string, object> results, ReliabilityHost host = null)
    {
        var report = new Dictionary<string, object>
        {
            ["scenario"] = scenario,
            ["measuredAtUtc"] = DateTime.UtcNow.ToString("O"),
            ["machine"] = await MachineAsync(),
            ["parameters"] = parameters,
            ["results"] = results
        };

        var directory = Environment.GetEnvironmentVariable("FXLINK_LOAD_RESULTS")
                        ?? Path.Combine(AppContext.BaseDirectory, "load-results");
        Directory.CreateDirectory(directory);
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(Path.Combine(directory, $"{scenario}.{RuntimeVersion()}.json"), json);
        Console.WriteLine($"LOAD {scenario}: {JsonSerializer.Serialize(results)}");
    }

    public static string RuntimeVersion() => $"net{Environment.Version.Major}";

    // The value at a percentile (0 to 1) of an unsorted sample.
    public static double Percentile(IReadOnlyList<double> sample, double percentile)
    {
        var sorted = sample.OrderBy(x => x).ToArray();
        return sorted.Length == 0 ? 0 : sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(percentile * sorted.Length) - 1)];
    }

    private static async Task<Dictionary<string, object>> MachineAsync()
    {
        var machine = new Dictionary<string, object>
        {
            ["os"] = RuntimeInformation.OSDescription,
            ["architecture"] = RuntimeInformation.OSArchitecture.ToString(),
            ["logicalCores"] = Environment.ProcessorCount,
            ["runtime"] = RuntimeInformation.FrameworkDescription,
            ["ci"] = Environment.GetEnvironmentVariable("CI") ?? "false"
        };

        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(RabbitMqBroker.ManagementUrl) };
            http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic",
                RabbitMqBroker.ManagementAuthorization);
            using var overview = JsonDocument.Parse(await http.GetStringAsync("/api/overview"));
            machine["rabbitmq"] = overview.RootElement.GetProperty("rabbitmq_version").GetString();
            machine["erlang"] = overview.RootElement.GetProperty("erlang_version").GetString();
        }
        catch
        {
            machine["rabbitmq"] = "unknown";
        }

        return machine;
    }
}
