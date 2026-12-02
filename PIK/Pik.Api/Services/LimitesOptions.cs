using System.Threading.RateLimiting;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Pik.Api.Services;

/// <summary>
/// Límites de peticiones por minuto (sección "Limites" de appsettings). Se cuentan en
/// ventanas fijas de 1 minuto. Las pruebas los suben mucho para que no estorben.
/// </summary>
public class LimitesOptions
{
    /// <summary>Nombre de la política para POST /api/auth/google.</summary>
    public const string Login = "login";

    /// <summary>Nombre de la política para POST /api/rollos/{id}/fotos.</summary>
    public const string Subida = "subida";

    /// <summary>Cualquier ruta de la API, por usuario o por IP. La galería pide una
    /// petición por foto, así que tiene que alcanzar para abrir varios rollos seguidos.</summary>
    public int PeticionesPorMinuto { get; set; } = 300;

    /// <summary>Inicios de sesión por IP. Una persona entra 1 o 2 veces; un ataque, cientos.</summary>
    public int LoginsPorMinuto { get; set; } = 10;

    /// <summary>Fotos por usuario. Cada foto tarda unos segundos en revelarse y subirse.</summary>
    public int FotosPorMinuto { get; set; } = 30;

    internal static FixedWindowRateLimiterOptions PorMinuto(int limite) => new()
    {
        PermitLimit = Math.Max(1, limite),
        Window = TimeSpan.FromMinutes(1),
        QueueLimit = 0, // si se pasa, se rechaza de inmediato (no se hace esperar)
    };

    /// <summary>El usuario del JWT si lo hay; si no, la IP.</summary>
    internal static string Clave(HttpContext contexto) =>
        contexto.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value is { } sub
            ? "usuario:" + sub
            : "ip:" + Ip(contexto);

    /// <summary>
    /// IP del cliente. Detrás de un proxy (Caddy, nginx) llega en X-Forwarded-For: hay que
    /// arrancar con ASPNETCORE_FORWARDEDHEADERS_ENABLED=true para que ASP.NET la use; si no,
    /// todos los usuarios parecerían venir de la IP del proxy.
    /// </summary>
    internal static string Ip(HttpContext contexto) =>
        contexto.Connection.RemoteIpAddress?.ToString() ?? "desconocida";
}
