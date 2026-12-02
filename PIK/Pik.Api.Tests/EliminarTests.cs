using System.Net;
using Microsoft.EntityFrameworkCore;
using Pik.Api.Models;

namespace Pik.Api.Tests;

/// <summary>Eliminar un rollo y eliminar la cuenta: en la base y en disco.</summary>
public class EliminarTests(FabricaPik fabrica) : IClassFixture<FabricaPik>
{
    private string EnDisco(string ruta) => Path.Combine(fabrica.RutaFotos, ruta);

    [Fact]
    public async Task Eliminar_un_rollo_borra_sus_fotos_de_la_base_y_del_disco()
    {
        var (cliente, _) = await Ayudas.EntrarAsync(fabrica);
        var rolloId = await Ayudas.CrearRolloAsync(cliente);
        await Ayudas.SubirFotoAsync(cliente, rolloId);
        var rutas = Ayudas.ConBase(fabrica, db => db.Fotos.Where(f => f.RolloId == rolloId)
            .Select(f => new[] { f.RutaArchivo, f.RutaRevelada! }).Single());
        Assert.All(rutas, r => Assert.True(File.Exists(EnDisco(r))));

        var respuesta = await cliente.DeleteAsync($"/api/rollos/{rolloId}");

        Assert.Equal(HttpStatusCode.NoContent, respuesta.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await cliente.GetAsync($"/api/rollos/{rolloId}")).StatusCode);
        Assert.Equal(0, Ayudas.ConBase(fabrica, db => db.Fotos.Count(f => f.RolloId == rolloId)));
        Assert.All(rutas, r => Assert.False(File.Exists(EnDisco(r))));
    }

    [Fact]
    public async Task No_se_puede_eliminar_el_rollo_de_otro_usuario()
    {
        var (duena, _) = await Ayudas.EntrarAsync(fabrica);
        var (otro, _) = await Ayudas.EntrarAsync(fabrica);
        var rolloId = await Ayudas.CrearRolloAsync(duena);

        Assert.Equal(HttpStatusCode.NotFound, (await otro.DeleteAsync($"/api/rollos/{rolloId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await duena.GetAsync($"/api/rollos/{rolloId}")).StatusCode);
    }

    [Fact]
    public async Task Eliminar_uno_que_se_revela_inicia_la_cola_ahora_y_no_antes()
    {
        var (cliente, _) = await Ayudas.EntrarAsync(fabrica);
        var a = await Ayudas.RolloCerradoAsync(cliente);
        await Ayudas.RolloCerradoAsync(cliente);
        var c = await Ayudas.RolloCerradoAsync(cliente);
        Assert.Equal(EstadoRollo.EnCola, Ayudas.ConBase(fabrica, db => db.Rollos.Find(c)!.Estado));

        // Que C lleve horas en la cola: una cola mal hecha lo haría empezar al cerrarse.
        await Ayudas.ConBase(fabrica, db => db.Rollos.Where(r => r.Id == c)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.FechaCierreUtc, DateTime.UtcNow.AddHours(-5))));

        var antes = DateTime.UtcNow;
        Assert.Equal(HttpStatusCode.NoContent, (await cliente.DeleteAsync($"/api/rollos/{a}")).StatusCode);

        var rolloC = Ayudas.ConBase(fabrica, db => db.Rollos.AsNoTracking().Single(r => r.Id == c));
        Assert.Equal(EstadoRollo.Revelando, rolloC.Estado);
        Assert.True(rolloC.FechaInicioReveladoUtc >= antes.AddSeconds(-1),
            $"Empezó {rolloC.FechaInicioReveladoUtc:O}, antes del borrado ({antes:O}).");
    }

    [Fact]
    public async Task Eliminar_la_cuenta_borra_todo_y_su_token_deja_de_servir()
    {
        var (cliente, auth) = await Ayudas.EntrarAsync(fabrica);
        var (vecino, authVecino) = await Ayudas.EntrarAsync(fabrica);
        var rolloId = await Ayudas.CrearRolloAsync(cliente);
        await Ayudas.SubirFotoAsync(cliente, rolloId);
        var rolloVecino = await Ayudas.CrearRolloAsync(vecino);
        await Ayudas.SubirFotoAsync(vecino, rolloVecino);
        var carpeta = EnDisco(auth.Usuario.Id.ToString());
        Assert.True(Directory.Exists(carpeta));

        var respuesta = await cliente.DeleteAsync("/api/auth/yo");

        Assert.Equal(HttpStatusCode.NoContent, respuesta.StatusCode);
        Assert.False(Directory.Exists(carpeta));
        Assert.False(Ayudas.ConBase(fabrica, db => db.Usuarios.Any(u => u.Id == auth.Usuario.Id)));
        Assert.False(Ayudas.ConBase(fabrica, db => db.Rollos.Any(r => r.Id == rolloId)));
        // El JWT aún no vence, pero la cuenta ya no existe: 401.
        Assert.Equal(HttpStatusCode.Unauthorized, (await cliente.GetAsync("/api/rollos")).StatusCode);

        // Lo del vecino sigue intacto.
        Assert.Equal(HttpStatusCode.OK, (await vecino.GetAsync($"/api/rollos/{rolloVecino}")).StatusCode);
        Assert.True(Directory.Exists(EnDisco(authVecino.Usuario.Id.ToString())));
    }

    [Fact]
    public async Task En_desarrollo_CORS_acepta_cualquier_origen()
    {
        var (cliente, _) = await Ayudas.EntrarAsync(fabrica);
        var peticion = new HttpRequestMessage(HttpMethod.Get, "/api/rollos");
        peticion.Headers.Add("Origin", "http://localhost:7357");

        var respuesta = await cliente.SendAsync(peticion);

        Assert.Equal("*", respuesta.Headers.GetValues("Access-Control-Allow-Origin").Single());
    }
}
