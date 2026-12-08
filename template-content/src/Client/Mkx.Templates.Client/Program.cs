using Mkx.Templates.Client.Extensions;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.Extensions.Logging;

var builder = WebAssemblyHostBuilder.CreateDefault(args);

builder.Logging.AddFilter("Microsoft.AspNetCore.Authorization", LogLevel.Warning);

builder.Services.AddClient(builder.HostEnvironment);

var app = builder.Build();

await app.RunAsync();
