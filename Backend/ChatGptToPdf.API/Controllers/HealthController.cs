using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ChatGptToPdf.API.Data;

namespace ChatGptToPdf.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Produces("application/json")]
    public class HealthController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<HealthController> _logger;

        public HealthController(
            ApplicationDbContext context,
            ILogger<HealthController> logger)
        {
            _context = context;
            _logger = logger;
        }

        /// <summary>
        /// Health check endpoint
        /// </summary>
        [HttpGet]
        [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
        public async Task<IActionResult> HealthCheck()
        {
            var health = new
            {
                status = "Healthy",
                timestamp = DateTime.UtcNow,
                uptime = DateTime.UtcNow - System.Diagnostics.Process.GetCurrentProcess().StartTime,
                services = new
                {
                    api = "Running",
                    database = "Unknown",
                    storage = "Unknown"
                }
            };

            try
            {
                // Check database connection
                var canConnect = await _context.Database.CanConnectAsync();
                health = health with
                {
                    services = new
                    {
                        api = "Running",
                        database = canConnect ? "Connected" : "Disconnected",
                        storage = "Available"
                    }
                };

                if (!canConnect)
                {
                    return StatusCode(503, health);
                }

                return Ok(health);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Health check failed");
                
                return StatusCode(503, new
                {
                    status = "Unhealthy",
                    timestamp = DateTime.UtcNow,
                    error = ex.Message
                });
            }
        }

        /// <summary>
        /// Detailed health check with system info
        /// </summary>
        [HttpGet("detailed")]
        [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
        public async Task<IActionResult> DetailedHealthCheck()
        {
            try
            {
                var dbConnection = await _context.Database.CanConnectAsync();
                
                var info = new
                {
                    status = dbConnection ? "Healthy" : "Unhealthy",
                    timestamp = DateTime.UtcNow,
                    uptime = DateTime.UtcNow - System.Diagnostics.Process.GetCurrentProcess().StartTime,
                    environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production",
                    database = new
                    {
                        connected = dbConnection,
                        provider = _context.Database.ProviderName,
                        // Note: Getting actual DB name would require additional query
                    },
                    system = new
                    {
                        os = Environment.OSVersion.VersionString,
                        machineName = Environment.MachineName,
                        processorCount = Environment.ProcessorCount,
                        currentDirectory = Environment.CurrentDirectory,
                        memory = new
                        {
                            totalMemory = GC.GetTotalMemory(false),
                            is64Bit = Environment.Is64BitOperatingSystem
                        }
                    }
                };

                return Ok(info);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Detailed health check failed");
                return StatusCode(500, new
                {
                    status = "Unhealthy",
                    timestamp = DateTime.UtcNow,
                    error = ex.Message
                });
            }
        }
    }
}