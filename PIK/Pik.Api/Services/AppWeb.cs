using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;

namespace Pik.Api.Services;

/// <summary>
/// Sirve la app web de Flutter (la salida de `flutter build web`) desde la misma API.
///
/// ¿Por qué desde la API? Con un solo dominio (https://pik.ejemplo.com):
///  - no hace falta CORS (la app y la API son el mismo origen);
///  - un solo certificado HTTPS y una sola dirección que registrar en Google;
///  - la app llama a la API con rutas relativas (/api/...).
///
/// La carpeta es AppWeb:Ruta (por defecto "app_web", junto a la API; ignorada por git).
/// Las FOTOS no tienen nada que ver con esto: siguen fuera, en almacenamiento/, y solo
/// salen por el endpoint que valida el revelado.
/// </summary>
public static class AppWeb
{
    public static void Servir(WebApplication app)
    {
        var ruta = Path.GetFullPath(Path.Combine(
            app.Environment.ContentRootPath, app.Configuration["AppWeb:Ruta"] ?? "app_web"));

        if (!File.Exists(Path.Combine(ruta, "index.html")))
        {
            app.Logger.LogInformation("Sin app web en {Ruta}: solo se sirve la API.", ruta);
            return;
        }

        var archivos = new PhysicalFileProvider(ruta);

        // Tipos que ASP.NET no conoce y que Flutter web usa (shader, LUTs, módulos JS...).
        var tipos = new FileExtensionContentTypeProvider();
        tipos.Mappings[".frag"] = "application/octet-stream";
        tipos.Mappings[".cube"] = "text/plain";
        tipos.Mappings[".mjs"] = "text/javascript";
        tipos.Mappings[".wasm"] = "application/wasm";
        tipos.Mappings[".symbols"] = "text/plain";

        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = archivos }); // "/" → index.html
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = archivos,
            ContentTypeProvider = tipos,
            // Flutter incluye archivos sin extensión (assets/NOTICES). Es seguro servirlos:
            // en esta carpeta solo está la salida de flutter build web.
            ServeUnknownFileTypes = true,
            DefaultContentType = "application/octet-stream",
            // Flutter no cambia el nombre de main.dart.js en cada versión: si el navegador lo
            // guardara, seguiría usando la app vieja tras actualizar. "no-cache" no significa
            // descargarlo siempre: el navegador pregunta si cambió y, si no, recibe un 304 vacío.
            OnPrepareResponse = contexto => contexto.Context.Response.Headers.CacheControl = "no-cache",
        });

        app.Logger.LogInformation("App web servida desde {Ruta}.", ruta);
    }
}
