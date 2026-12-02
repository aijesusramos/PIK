using System.Net;
using System.Net.Http.Json;
using Pik.Api.Contracts;

namespace Pik.Api.Tests;

/// <summary>Configuración como en el servidor: app web, CORS cerrado y cuota de espacio.</summary>
public class ProduccionTests(FabricaProduccion fabrica) : IClassFixture<FabricaProduccion>
{
    [Fact]
    public async Task Sirve_la_app_web_en_la_raiz_sin_cache_en_el_arranque()
    {
        var cliente = fabrica.CreateClient();

        var inicio = await cliente.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, inicio.StatusCode);
        Assert.Contains("<title>PIK</title>", await inicio.Content.ReadAsStringAsync());
        Assert.True(inicio.Headers.CacheControl?.NoCache); // si no, la app no se actualizaría

        var arranque = await cliente.GetAsync("/flutter_bootstrap.js");
        Assert.True(arranque.Headers.CacheControl?.NoCache);

        // También los demás: main.dart.js no cambia de nombre entre versiones.
        var shader = await cliente.GetAsync("/assets/shaders/pik_develop.frag");
        Assert.True(shader.Headers.CacheControl?.NoCache);
    }

    [Theory]
    [InlineData("/assets/shaders/pik_develop.frag")] // extensión que ASP.NET no conoce
    [InlineData("/assets/NOTICES")]                  // sin extensión
    public async Task Sirve_los_archivos_raros_de_Flutter(string ruta)
    {
        var respuesta = await fabrica.CreateClient().GetAsync(ruta);
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
    }

    [Fact]
    public async Task Una_ruta_de_API_que_no_existe_da_404_y_no_la_app()
    {
        var respuesta = await fabrica.CreateClient().GetAsync("/api/no-existe");
        Assert.Equal(HttpStatusCode.NotFound, respuesta.StatusCode);
    }

    [Fact]
    public async Task En_produccion_CORS_no_acepta_otros_sitios()
    {
        var (cliente, _) = await Ayudas.EntrarAsync(fabrica);
        var peticion = new HttpRequestMessage(HttpMethod.Get, "/api/rollos");
        peticion.Headers.Add("Origin", "https://sitio-malicioso.com");

        var respuesta = await cliente.SendAsync(peticion);

        Assert.False(respuesta.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Sin_espacio_no_se_pueden_subir_mas_fotos()
    {
        var (cliente, _) = await Ayudas.EntrarAsync(fabrica);
        var rolloId = await Ayudas.CrearRolloAsync(cliente);

        // Cada foto de prueba ocupa 16 bytes; la cuota es de ~52 bytes (caben 3).
        HttpResponseMessage respuesta;
        var subidas = 0;
        while ((respuesta = await Ayudas.SubirFotoAsync(cliente, rolloId)).StatusCode == HttpStatusCode.Created)
            subidas++;

        Assert.Equal(HttpStatusCode.Conflict, respuesta.StatusCode);
        Assert.Equal(3, subidas);
        var error = await respuesta.Content.ReadFromJsonAsync<ErrorRespuesta>();
        Assert.Contains("límite de espacio", error!.Mensaje);
    }
}

/// <summary>Rate limiting del inicio de sesión.</summary>
public class LimitesTests(FabricaLimitada fabrica) : IClassFixture<FabricaLimitada>
{
    [Fact]
    public async Task Demasiados_inicios_de_sesion_seguidos_dan_429_con_mensaje()
    {
        var cliente = fabrica.CreateClient();
        var estados = new List<HttpStatusCode>();
        HttpResponseMessage? ultima = null;
        for (var i = 0; i < FabricaLimitada.Logins + 2; i++)
        {
            ultima = await cliente.PostAsJsonAsync("/api/auth/google", new { idToken = "token-falso" });
            estados.Add(ultima.StatusCode);
        }

        // Los primeros llegan al controlador (401: token falso); después, 429.
        Assert.All(estados.Take(FabricaLimitada.Logins), e => Assert.Equal(HttpStatusCode.Unauthorized, e));
        Assert.Equal(HttpStatusCode.TooManyRequests, estados[^1]);
        Assert.True(ultima!.Headers.Contains("Retry-After"));
        var error = await ultima.Content.ReadFromJsonAsync<ErrorRespuesta>();
        Assert.Contains("Demasiadas solicitudes", error!.Mensaje);
    }
}
