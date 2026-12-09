using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Organessonium.Services;

namespace Organessonium.ElectronBackend;

internal static class MediaServer
{
    internal static async Task<WebApplication> StartAsync(PreviewResourceRegistry resources, string key, CancellationToken token)
    {
        var expected = Encoding.ASCII.GetBytes(key);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Listen(IPAddress.Loopback, 0);
        });
        var app = builder.Build();
        app.Run(async request =>
        {
            var supplied = request.Request.Headers["X-Organessonium-Host"].ToString();
            if (supplied.Length != expected.Length || !CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(supplied)))
            {
                request.Response.StatusCode = 404;
                return;
            }
            var response = await resources.OpenAsync("https://" + PreviewResourceRegistry.Host + request.Request.Path.ToUriComponent() +
                request.Request.QueryString.ToUriComponent(), request.Request.Method, request.Request.Headers.Range.ToString());
            await using var content = response.Content;
            request.Response.StatusCode = response.Status;
            foreach (var line in response.Headers.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = line.IndexOf(':');
                if (separator > 0) request.Response.Headers[line[..separator]] = line[(separator + 1)..].Trim();
            }
            if (content != null) await content.CopyToAsync(request.Response.Body, 64 * 1024, request.RequestAborted);
        });
        await app.StartAsync(token);
        return app;
    }
}
