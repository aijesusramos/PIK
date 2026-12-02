namespace Pik.Api.Tests;

/// <summary>Límite de inicios de sesión bajo, para probar el rate limiting.</summary>
public class FabricaLimitada : FabricaPik
{
    public const int Logins = 3;

    public FabricaLimitada()
    {
        // Después del constructor base: estas variables reemplazan las suyas.
        Environment.SetEnvironmentVariable("Limites__LoginsPorMinuto", Logins.ToString());
    }
}

/// <summary>
/// Como en el servidor: entorno "Production" (sin user-secrets ni CORS abierto), una app web
/// de mentira en AppWeb:Ruta y una cuota de espacio diminuta.
/// </summary>
public class FabricaProduccion : FabricaPik
{
    public string RutaAppWeb { get; } = Path.Combine(Path.GetTempPath(), $"pik_test_web_{Guid.NewGuid():N}");

    protected override string Entorno => "Production";

    public FabricaProduccion()
    {
        // Lo mínimo que deja flutter build web, con los tipos de archivo "raros".
        Directory.CreateDirectory(Path.Combine(RutaAppWeb, "assets", "shaders"));
        File.WriteAllText(Path.Combine(RutaAppWeb, "index.html"), "<!DOCTYPE html><title>PIK</title>");
        File.WriteAllText(Path.Combine(RutaAppWeb, "flutter_bootstrap.js"), "// arranque");
        File.WriteAllBytes(Path.Combine(RutaAppWeb, "assets", "shaders", "pik_develop.frag"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(RutaAppWeb, "assets", "NOTICES"), "licencias");

        Environment.SetEnvironmentVariable("AppWeb__Ruta", RutaAppWeb);
        Environment.SetEnvironmentVariable("Almacenamiento__CuotaMegasPorUsuario", "0.00005"); // ~52 bytes: caben 3 fotos de prueba (16 bytes)
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { Directory.Delete(RutaAppWeb, recursive: true); } catch (IOException) { }
    }
}
