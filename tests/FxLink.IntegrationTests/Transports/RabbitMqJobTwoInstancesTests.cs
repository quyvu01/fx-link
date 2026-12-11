using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FxLink.Abstractions;
using FxLink.Extensions;
using FxLink.IntegrationTests.Support;
using FxLink.RabbitMq.Extensions;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

public class RabbitMqJobTwoInstancesTests
{
    private static async Task RunAsync(Func<IPublisher, TwoInstanceJobs.Recorder, Task> body)
    {
        if (!await LocalBrokers.IsReachableAsync("localhost", 5672) ||
            !await LocalBrokers.IsReachableAsync("localhost", 15672))
            return; // RabbitMQ with the management plugin isn't reachable — skipped, not failed.

        var vhost = $"fxlink-twoinstances-{Guid.NewGuid():N}";
        using var http = new HttpClient { BaseAddress = new Uri("http://localhost:15672") };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes("guest:guest")));
        (await http.PutAsync($"/api/vhosts/{vhost}", new StringContent("{}", Encoding.UTF8, "application/json")))
            .EnsureSuccessStatusCode();
        (await http.PutAsync($"/api/permissions/{vhost}/guest",
                new StringContent("""{"configure":".*","write":".*","read":".*"}""", Encoding.UTF8,
                    "application/json")))
            .EnsureSuccessStatusCode();

        try
        {
            await TwoInstanceJobs.RunAsync(o =>
            {
                o.AddRabbitMq(c =>
                {
                    c.Host("localhost", vhost);
                    c.ConcurrentMessageLimit(1); // the in-memory repository takes no locks
                });
                o.UseRabbitMqDelayScheduler();
            }, body);

            // The per-instance queues (and their retry and dead-letter queues) go away with the instance.
            await Polling.WaitUntilAsync(() => !PerInstanceQueues(http, vhost).Any(), TimeSpan.FromSeconds(20),
                pollMs: 500);
        }
        finally
        {
            await http.DeleteAsync($"/api/vhosts/{vhost}");
        }
    }

    private static IEnumerable<string> PerInstanceQueues(HttpClient http, string vhost)
    {
        using var queues = JsonDocument.Parse(http.GetStringAsync($"/api/queues/{vhost}").GetAwaiter().GetResult());
        return queues.RootElement.EnumerateArray()
            .Select(q => q.GetProperty("name").GetString()!)
            .Where(name => Regex.IsMatch(name, @"\.[0-9a-f]{32}(\.|$)"))
            .ToArray();
    }

    [Fact]
    public Task Every_job_runs_once_on_the_instance_that_got_its_slot() =>
        RunAsync(TwoInstanceJobs.EveryJobRunsOnceAsync);

    [Fact]
    public Task Cancel_reaches_the_instance_that_runs_the_job() =>
        RunAsync(TwoInstanceJobs.CancelReachesTheRunningInstanceAsync);
}
