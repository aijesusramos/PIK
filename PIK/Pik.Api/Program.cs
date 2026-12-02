using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Pik.Api.Contracts;
using Pik.Api.Data;
using Pik.Api.Models;
using Pik.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// ---------- Base de datos (SQLite) ----------
// "Data Source=pik.db" es relativo. SQLite lo resolvería contra la carpeta desde donde se
// lanzó el proceso, mientras que la configuración y las fotos usan la carpeta del proyecto
// (ContentRootPath). Si no coinciden (p. ej. con --contentRoot), se crearía un pik.db vacío
// y parecería que se perdieron los rollos. Por eso se resuelve contra ContentRootPath.
var cadenaSqlite = new SqliteConnectionStringBuilder(
    builder.Configuration.GetConnectionString("Pik")
    ?? throw new InvalidOperationException("Falta ConnectionStrings:Pik en appsettings."));
if (!Path.IsPathRooted(cadenaSqlite.DataSource) && cadenaSqlite.DataSource != ":memory:")
    cadenaSqlite.DataSource = Path.Combine(builder.Environment.ContentRootPath, cadenaSqlite.DataSource);

builder.Services.AddDbContext<PikDbContext>(options =>
    options.UseSqlite(cadenaSqlite.ToString()));

// ---------- JWT ----------
var seccionJwt = builder.Configuration.GetSection("Jwt");
builder.Services.Configure<JwtOptions>(seccionJwt);
var jwt = seccionJwt.Get<JwtOptions>()
    ?? throw new InvalidOperationException("Falta la sección \"Jwt\" en appsettings.");

if (Encoding.UTF8.GetByteCount(jwt.Key) < 32)
    throw new InvalidOperationException("Jwt:Key debe tener al menos 32 caracteres.");

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        // Conserva los nombres originales de los claims ("sub", "email"...).
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(1)
        };
        options.Events = new JwtBearerEvents
        {
            // Un JWT sigue siendo válido hasta que vence (24 h). Si la cuenta se eliminó antes,
            // se rechaza aquí: así un teléfono con la sesión abierta ya no puede usarla.
            OnTokenValidated = async contexto =>
            {
                var sub = contexto.Principal?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
                var db = contexto.HttpContext.RequestServices.GetRequiredService<PikDbContext>();
                if (!Guid.TryParse(sub, out var id) || !await db.Usuarios.AnyAsync(u => u.Id == id))
                    contexto.Fail("La cuenta ya no existe.");
            }
        };
    });
builder.Services.AddAuthorization();

// ---------- Servicios de PIK ----------
builder.Services.AddScoped<CuentasService>();

// Inicio de sesión con Google: validar el ID token que manda la app.
builder.Services.Configure<GoogleOptions>(builder.Configuration.GetSection("Google"));
builder.Services.AddSingleton<IValidadorGoogle, ValidadorGoogle>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddScoped<RolloService>();

// Fotos en carpeta privada del servidor, cifradas con AES-256-GCM.
// La clave se valida aquí: si falta o no mide 32 bytes, la API no arranca.
var seccionAlmacen = builder.Configuration.GetSection("Almacenamiento");
builder.Services.Configure<AlmacenamientoOptions>(seccionAlmacen);
var claveFotos = ClaveFotos.Desde(seccionAlmacen["ClaveCifrado"]);
builder.Services.AddSingleton<AlmacenamientoLocal>();
builder.Services.AddSingleton<IAlmacenamientoFotos>(sp =>
    new AlmacenamientoCifrado(sp.GetRequiredService<AlmacenamientoLocal>(), claveFotos));

// Revelado: tiempos y tarea en segundo plano
builder.Services.Configure<ReveladoOptions>(builder.Configuration.GetSection("Revelado"));
builder.Services.AddHostedService<ReveladoWorker>();

// ---------- CORS ----------
// Solo hace falta cuando la app web corre en OTRO origen que la API (en desarrollo:
// flutter run en localhost:7357 → API en localhost:5292). En producción la API sirve la
// app web desde su mismo dominio, así que no necesita CORS. Las apps nativas tampoco.
//   - Cors:Origenes configurado → solo esos orígenes.
//   - Sin configurar, en desarrollo → cualquiera.
//   - Sin configurar, en producción → ninguno (ningún otro sitio puede llamar a la API).
var origenesCors = builder.Configuration.GetSection("Cors:Origenes").Get<string[]>() ?? [];
builder.Services.AddCors(options =>
{
    options.AddPolicy("PikApp", politica =>
    {
        if (origenesCors.Length > 0) politica.WithOrigins(origenesCors);
        else if (builder.Environment.IsDevelopment()) politica.AllowAnyOrigin();
        politica.AllowAnyHeader().AllowAnyMethod();
    });
});

// ---------- Límites de peticiones (rate limiting) ----------
// Protegen contra abuso: alguien intentando miles de inicios de sesión o subiendo fotos
// sin parar. Si se pasa del límite, la API responde 429 con un mensaje y "Retry-After".
builder.Services.Configure<LimitesOptions>(builder.Configuration.GetSection("Limites"));
var limites = builder.Configuration.GetSection("Limites").Get<LimitesOptions>() ?? new LimitesOptions();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (contexto, ct) =>
    {
        if (contexto.Lease.TryGetMetadata(MetadataName.RetryAfter, out var espera))
            contexto.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(espera.TotalSeconds)).ToString();
        await contexto.HttpContext.Response.WriteAsJsonAsync(
            new ErrorRespuesta("Demasiadas solicitudes. Espera un momento e intenta de nuevo."), ct);
    };

    // Todas las rutas de la API: por usuario (si trae JWT) o por IP.
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(contexto =>
        RateLimitPartition.GetFixedWindowLimiter(LimitesOptions.Clave(contexto), _ =>
            LimitesOptions.PorMinuto(limites.PeticionesPorMinuto)));

    // Inicio de sesión: por IP (todavía no hay usuario).
    options.AddPolicy(LimitesOptions.Login, contexto =>
        RateLimitPartition.GetFixedWindowLimiter("ip:" + LimitesOptions.Ip(contexto), _ =>
            LimitesOptions.PorMinuto(limites.LoginsPorMinuto)));

    // Subida de fotos: por usuario.
    options.AddPolicy(LimitesOptions.Subida, contexto =>
        RateLimitPartition.GetFixedWindowLimiter(LimitesOptions.Clave(contexto), _ =>
            LimitesOptions.PorMinuto(limites.FotosPorMinuto)));
});

// ---------- Controladores ----------
builder.Services
    .AddControllers()
    // Enums como texto en JSON: "BlancoNegro", "Revelando"...
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddOpenApi();

var app = builder.Build();

// Aplica las migraciones pendientes antes de aceptar peticiones (y antes de que arranque
// ReveladoWorker). Así una base nueva o desactualizada nunca deja la API sin tablas.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<PikDbContext>();
    var pendientes = db.Database.GetPendingMigrations().ToList();
    db.Database.Migrate();
    app.Logger.LogInformation("Base de datos: {Ruta} (migraciones aplicadas ahora: {Cantidad})",
        cadenaSqlite.DataSource, pendientes.Count);
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

// La app web (flutter build web), si existe la carpeta AppWeb:Ruta. Va antes de los límites
// de peticiones: cargar la app pide ~30 archivos y no deben contar como abuso.
AppWeb.Servir(app);

app.UseCors("PikApp");

app.UseAuthentication(); // ¿quién eres? (lee el JWT)
app.UseRateLimiter();    // después de autenticar: así el límite puede ser por usuario
app.UseAuthorization();  // ¿puedes hacer esto? ([Authorize])

app.MapControllers();

app.Run();

// Para las pruebas de integración (WebApplicationFactory<Program> en Pik.Api.Tests).
public partial class Program;
