global using server.Common.Api;
using Scalar.AspNetCore;
using server;
using server.Features.Movies;

var builder = WebApplication.CreateBuilder(args);

// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

// Check validation attributes on endpoint parameters, and describe errors as ProblemDetails.
builder.Services.AddValidation();
builder.Services.AddProblemDetails();
// Registered after the built-in writer, so it's only used when that one refuses.
builder.Services.AddSingleton<IProblemDetailsWriter, FallbackProblemDetailsWriter>();

// By default this is true in Development, where a missing parameter throws an exception
// instead of returning 400. Use the production behaviour everywhere.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);

builder.AddServices();

// Commands run with the app's configuration and services, but without the web server.
var runBackfill = args.Contains(SiteIdBackfillCommand.Name);
if (runBackfill)
{
    // Keep the command's output readable: no line for every SQL statement and HTTP request.
    // Warnings still show, such as the Wikidata client's when it fails.
    builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
    builder.Logging.AddFilter("System.Net.Http", LogLevel.Warning);
}

var app = builder.Build();

if (runBackfill)
{
    // Disposing the app flushes the console log before the process exits.
    await using (app) return await SiteIdBackfillCommand.RunAsync(app.Services, Console.Out);
}

// Unhandled exceptions. Development keeps the detailed developer exception page.
if (!app.Environment.IsDevelopment()) app.UseExceptionHandler();
app.UseStatusCodePages(); // Error responses without a body

app.MapEndpoints();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapScalarApiReference();
    app.MapOpenApi();
}

app.UseHttpsRedirection();

app.Run();
return 0;