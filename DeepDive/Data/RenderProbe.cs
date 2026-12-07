using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;

namespace DeepDive;

internal static class RenderProbe
{
    internal static async Task RunAsync()
    {
        Uri service;
        try { service = RenderStore.ServiceAddress(); }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(ex.Message, "Render check");
            return;
        }

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        var samples = new List<string>();
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            var timer = Stopwatch.StartNew();
            try
            {
                using var response = await client.GetAsync(new Uri(service, "/ready")).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (body.RootElement.ValueKind != JsonValueKind.Object ||
                    !body.RootElement.TryGetProperty("status", out var status) ||
                    status.ValueKind != JsonValueKind.String || status.GetString() != "ready")
                    throw new JsonException("Unexpected readiness response.");
                samples.Add($"Request {attempt}: {timer.ElapsedMilliseconds} ms");
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
            {
                samples.Add($"Request {attempt} failed after {timer.ElapsedMilliseconds} ms: {ex.Message}");
                break;
            }
        }

        MessageBox.Show(string.Join(Environment.NewLine, samples), "Render database round trip");
    }
}
