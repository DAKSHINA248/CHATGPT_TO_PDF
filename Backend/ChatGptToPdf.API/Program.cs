using Microsoft.EntityFrameworkCore;
using ChatGptToPdf.API.Data;
using ChatGptToPdf.API.Services.Interfaces;
using ChatGptToPdf.API.Services.Implementations;
using ChatGptToPdf.API.Services.Rendering;
using ChatGptToPdf.API.Services.Extraction;
using ChatGptToPdf.API.Models;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles;
        options.JsonSerializerOptions.WriteIndented = true;
        options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    });

// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new Microsoft.OpenApi.OpenApiInfo
    {
        Title = "ChatGPT to PDF Converter API",
        Version = "v1",
        Description = "API for converting ChatGPT conversations to PDF",
        Contact = new Microsoft.OpenApi.OpenApiContact
        {
            Name = "SATYA VARDHAN",
            Email = "svardhan278@gmail.com"
        }
    });
});

// Configure Database
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

// PDF rendering: the only Chromium instance is created lazily and shared across exports;
// concurrent exports are throttled so large conversations queue instead of exhausting memory.
var maxConcurrentRenders = builder.Configuration
    .GetSection("PdfSettings:MaxConcurrentRenders")
    .Get<int?>() ?? PlaywrightPdfEngine.DefaultMaxConcurrentRenders;
builder.Services.AddSingleton(new PlaywrightPdfEngine.EngineOptions(maxConcurrentRenders));
builder.Services.AddSingleton<PlaywrightPdfEngine>();
// Mermaid diagrams render in the same Chromium infrastructure, with the library bundled
// locally. The renderer is lazy: nothing starts unless a conversation has a diagram.
builder.Services.AddSingleton<MermaidDiagramRenderer>();
// Conversation extraction also runs in Chromium: each provider's share page is read as
// rendered DOM through one shared browser, and the extractors are selected by the detected
// provider of the submitted link.
builder.Services.AddSingleton<ChatBrowserHost>();
builder.Services.AddSingleton<IConversationExtractor, ChatGptConversationExtractor>();
builder.Services.AddSingleton<IConversationExtractor, GeminiConversationExtractor>();
builder.Services.AddSingleton<IConversationExtractor, GrokConversationExtractor>();
builder.Services.AddScoped<IPdfGeneratorService, HtmlPdfGeneratorService>();
builder.Services.AddScoped<IChatService, ChatService>();
builder.Services.AddScoped<IFileStorageService, FileStorageService>();

builder.Services.AddHttpClient("ChatGpt", client =>
{
    client.Timeout = TimeSpan.FromSeconds(90);
    client.DefaultRequestHeaders.UserAgent.ParseAdd(
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
});

// Used by the PDF exporter to resolve conversation images before rendering.
builder.Services.AddHttpClient("PdfImages", client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
    client.DefaultRequestHeaders.UserAgent.ParseAdd(
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
});

// Add CORS for frontend
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAll",
        policy =>
        {
            policy.AllowAnyOrigin()
                   .AllowAnyMethod()
                   .AllowAnyHeader();
        });
});

var app = builder.Build();

// Configure the HTTP request pipeline
app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "ChatGPT to PDF API V1");
    c.RoutePrefix = "swagger";
});

app.UseHttpsRedirection();

app.UseCors("AllowAll");

app.UseAuthorization();

app.MapControllers();

// Ensure database is created
using (var scope = app.Services.GetRequiredService<IServiceScopeFactory>().CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await dbContext.Database.EnsureCreatedAsync();
}

app.Run();