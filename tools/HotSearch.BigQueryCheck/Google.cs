using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace HotSearch.BigQueryCheck;

// Raised for any failure that should print one clear line and exit with 1.
internal sealed class CheckException(string message) : Exception(message);

// Talks to Google with HttpClient only. A response body is never printed on success.
// On failure only the HTTP status and Google's error.message are shown.
internal static class Google
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    // Runs "gcloud auth print-access-token". On Windows gcloud is a .cmd script so it goes through cmd.
    public static async Task<string> TokenAsync()
    {
        var start = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() ? "cmd" : "gcloud",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (OperatingSystem.IsWindows())
        {
            start.ArgumentList.Add("/c");
            start.ArgumentList.Add("gcloud");
        }
        start.ArgumentList.Add("auth");
        start.ArgumentList.Add("print-access-token");

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new CheckException("Could not start gcloud.");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new CheckException("Could not start gcloud. Install the Google Cloud CLI and sign in.");
        }

        using (process)
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var token = (await output).Trim();
            await errors;
            if (process.ExitCode != 0 || token.Length == 0)
            {
                throw new CheckException("gcloud did not give an access token. Run: gcloud auth login");
            }

            return token;
        }
    }

    // Sends one request. Returns the parsed response. Throws CheckException with the status and Google's message.
    public static async Task<JsonDocument> SendAsync(
        string token, HttpMethod method, string url, string? body = null, string contentType = "application/json")
    {
        var (status, document) = await TrySendAsync(token, method, url, body, contentType);
        if (status is >= 200 and < 300)
        {
            return document;
        }

        var message = ErrorMessage(document);
        document.Dispose();
        throw new CheckException($"HTTP {status}: {message}");
    }

    // Sends one request and returns the status with the parsed body. The caller decides what a status means.
    public static async Task<(int Status, JsonDocument Document)> TrySendAsync(
        string token, HttpMethod method, string url, string? body = null, string contentType = "application/json")
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, contentType);
        }

        using var response = await Http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text.Length == 0 ? "{}" : text);
        }
        catch (JsonException)
        {
            document = JsonDocument.Parse("{}");
        }

        return ((int)response.StatusCode, document);
    }

    // Google's error.message only. Healthcare read errors may use another shape so fall back to a fixed text.
    public static string ErrorMessage(JsonDocument document)
    {
        if (document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("error", out var error)
            && error.ValueKind == JsonValueKind.Object
            && error.TryGetProperty("message", out var message)
            && message.ValueKind == JsonValueKind.String)
        {
            return message.GetString() ?? "No message.";
        }

        // A Healthcare search error is an OperationOutcome. Its diagnostics say what is not supported.
        if (document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("issue", out var issues)
            && issues.ValueKind == JsonValueKind.Array
            && issues.GetArrayLength() > 0
            && issues[0].TryGetProperty("diagnostics", out var diagnostics)
            && diagnostics.ValueKind == JsonValueKind.String)
        {
            return diagnostics.GetString() ?? "No message.";
        }

        return "No error message in the response.";
    }
}
