using Playback.Api.Endpoints;
using Playback.Api.Translation;
using Playback.Api.Security;
using Playback.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
PlaybackEnvironment.ConfigureStorage(builder.Configuration);

builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.WebHost.UseUrls(PlaybackEnvironment.ListenUrl);
builder.Services.AddHttpContextAccessor();
var access = new DemoAccess(builder.Environment);
access.AddServices(builder.Services);
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.WithOrigins("http://localhost:5173", "http://127.0.0.1:5173")
        .AllowAnyHeader()
        .AllowAnyMethod()));

builder.Services.AddPlayback();
if (Environment.GetEnvironmentVariable("PLAYBACK_AUTO_TRANSLATION") != "no")
{
    builder.Services.AddSingleton<TranslationAgent>();
    builder.Services.AddHostedService(s => s.GetRequiredService<TranslationAgent>());
}

var app = builder.Build();
app.UseMiddleware<ApiExceptionMiddleware>();
app.UseRouting();
if (!access.Enabled) app.UseCors();
access.Use(app);
if (access.Enabled) app.UseMiddleware<WorkspaceAccessMiddleware>();
app.UseWebSockets();
app.UseDefaultFiles();
// The PDF reader's worker is a JavaScript module (.mjs), which the default type list may not name.
var contentTypes = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
contentTypes.Mappings[".mjs"] = "text/javascript";
app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = contentTypes });
app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));

app.MapHealth();
app.MapSessions();
app.MapGroups();
app.MapCapture();
app.MapChunks();
app.MapSpeakers();
app.MapRerun();
app.MapConcepts();
app.MapNotes();
app.MapExports();
app.MapTerms();
app.MapAsk();
app.MapActivity();
app.MapTesting();
// Unknown API paths remain API errors instead of returning the SPA's HTML.
app.Map("/api/{**path}", () => Results.NotFound(new { error = "API route not found" }));
app.MapFallbackToFile("index.html");

app.Run();
