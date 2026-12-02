using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Pik.Api.Contracts;
using Pik.Api.Data;

namespace Pik.Api.Tests;

/// <summary>Pasos repetidos en las pruebas: entrar, crear un rollo, subir una foto, cerrar.</summary>
public static class Ayudas
{
    /// <summary>Cliente con la sesión de un usuario nuevo (Google falso).</summary>
    public static async Task<(HttpClient Cliente, AuthRespuesta Auth)> EntrarAsync(FabricaPik fabrica)
    {
        var cliente = fabrica.CreateClient();
        var u = Guid.NewGuid().ToString("N")[..8];
        var respuesta = await cliente.PostAsJsonAsync("/api/auth/google",
            new { idToken = fabrica.Google.Token($"sub-{u}", $"prueba.{u}@gmail.com") });
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        var auth = (await respuesta.Content.ReadFromJsonAsync<AuthRespuesta>())!;
        cliente.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
        return (cliente, auth);
    }

    public static async Task<Guid> CrearRolloAsync(HttpClient cliente, int capacidad = 6)
    {
        var r = await cliente.PostAsJsonAsync("/api/rollos", new { filtro = "Original", capacidad });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();
    }

    public static async Task<HttpResponseMessage> SubirFotoAsync(HttpClient cliente, Guid rolloId, Guid? fotoId = null)
    {
        using var formulario = new MultipartFormDataContent
        {
            { new StringContent((fotoId ?? Guid.NewGuid()).ToString()), "id" },
            { Imagen([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4]), "archivo", "original.jpg" },
            { Imagen([0xFF, 0xD8, 0xFF, 0xE0, 5, 6, 7, 8]), "revelada", "revelada.jpg" },
        };
        return await cliente.PostAsync($"/api/rollos/{rolloId}/fotos", formulario);
    }

    /// <summary>Rollo con una foto, ya cerrado (queda Revelando o En cola).</summary>
    public static async Task<Guid> RolloCerradoAsync(HttpClient cliente)
    {
        var id = await CrearRolloAsync(cliente);
        Assert.Equal(HttpStatusCode.Created, (await SubirFotoAsync(cliente, id)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await cliente.PostAsync($"/api/rollos/{id}/cerrar", null)).StatusCode);
        return id;
    }

    public static T ConBase<T>(FabricaPik fabrica, Func<PikDbContext, T> accion)
    {
        using var scope = fabrica.Services.CreateScope();
        return accion(scope.ServiceProvider.GetRequiredService<PikDbContext>());
    }

    private static ByteArrayContent Imagen(byte[] bytes)
    {
        var contenido = new ByteArrayContent(bytes);
        contenido.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return contenido;
    }
}
