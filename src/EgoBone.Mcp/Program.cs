using EgoBone.Mcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

// CRITICAL for stdio MCP transport: route ALL logs to stderr so stdout carries pure JSON-RPC frames.
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options =>
{
    options.LogToStandardErrorThreshold = LogLevel.Trace;
});

builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new()
        {
            Name = "EgoBone.Mcp",
            Version = "0.1.0"
        };
    })
    .WithStdioServerTransport()
    .WithTools<EgoBoneTools>(McpJsonContext.Default.Options)
    .WithResources<EgoBoneResources>()
    .WithPrompts<EgoBonePrompts>(McpJsonContext.Default.Options);

using IHost host = builder.Build();
await host.RunAsync();
