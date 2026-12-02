# Despliegue de PIK

PIK se publica como **una sola aplicación**: la API (ASP.NET Core) sirve también la app web
(Flutter) desde el mismo dominio. Así no hace falta CORS, hay un solo certificado HTTPS y
una sola dirección que registrar en Google.

```
https://pik.tudominio.com/          → app web (Pik.Api/app_web, salida de flutter build web)
https://pik.tudominio.com/api/...   → API
```

## 1. Generar la publicación (en tu PC)

```powershell
cd D:\dev\PM\PIK
.\publicar.ps1                 # deja todo en .\publicacion (ignorada por git)
```

El script compila la app web en release con `API_URL` vacío (la app llama a su propio
dominio), la copia a `Pik.Api/app_web` y corre `dotnet publish`. La publicación **no**
incluye `pik.db`, `almacenamiento/` ni `appsettings.Development.json`.

En el servidor se ejecuta con el runtime de .NET 10 (ASP.NET Core):

```bash
dotnet Pik.Api.dll
```

## 2. Variables de entorno del servidor

En ASP.NET Core, `__` (doble guion bajo) equivale a `:` en appsettings.
**Las claves nunca van en appsettings.json ni en git.**

| Variable | Obligatoria | Valor |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | sí | `Production` |
| `ASPNETCORE_URLS` | sí | `http://localhost:8080` (detrás del proxy HTTPS) |
| `Jwt__Key` | sí | clave aleatoria, mínimo 32 caracteres |
| `Almacenamiento__ClaveCifrado` | sí | 32 bytes aleatorios en Base64 (cifra las fotos) |
| `ConnectionStrings__Pik` | recomendada | `Data Source=/srv/pik/datos/pik.db` (fuera de la carpeta de la app) |
| `Almacenamiento__RutaFotos` | recomendada | `/srv/pik/datos/fotos` |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | sí, con proxy | `true`: la IP real del usuario (límites) y HTTPS |
| `Almacenamiento__CuotaMegasPorUsuario` | no | `1024` por defecto (0 = sin límite) |
| `Limites__LoginsPorMinuto` / `__FotosPorMinuto` / `__PeticionesPorMinuto` | no | 10 / 30 / 300 |
| `Cors__Origenes__0` | no | solo si la app web corre en otro dominio |
| `Google__ClientIds__0` | no | ya está en appsettings.json (no es secreto) |

`Revelado:MinutosPorHora` vale 60 en `appsettings.json` (horas reales). El valor 1 solo
está en `appsettings.Development.json`, que no se publica.

Generar las claves:

```bash
openssl rand -base64 32        # Linux / macOS (sirve para las dos)
```

```powershell
# Windows PowerShell 5.1
$b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b)
```

⚠️ **Guarda `Almacenamiento__ClaveCifrado` en un lugar seguro y aparte de los respaldos.**
Si se pierde, las fotos no se pueden descifrar. Si se filtra junto con los respaldos, el
cifrado no sirve de nada.

## 3. HTTPS (proxy inverso)

La API escucha en HTTP local y un proxy (Caddy, nginx) pone el HTTPS con un certificado de
Let's Encrypt. Con Caddy basta:

```
pik.tudominio.com {
    reverse_proxy localhost:8080
}
```

Sin HTTPS no funcionan ni la cámara del navegador ni el inicio de sesión con Google.

## 4. Google Cloud

En el cliente OAuth web (Google Auth Platform → Clientes):
- **Orígenes autorizados de JavaScript:** agrega `https://pik.tudominio.com`.

En **Público** (modo Prueba):
- Agrega el correo de cada amigo en **Usuarios de prueba** (hasta 100). Solo ellos podrán entrar.

## 5. Datos y respaldos

Lo que hay que respaldar (con la API detenida, o copiando la base con `sqlite3 .backup`):
- `pik.db` (y `pik.db-wal` si existe),
- la carpeta de fotos (ya están cifradas),
- **aparte**, la clave de cifrado y `Jwt__Key`.

La API aplica las migraciones sola al arrancar.

## 6. Protecciones incluidas

- Fotos cifradas en reposo (AES-256-GCM), fuera de la carpeta pública, solo por el endpoint
  que valida dueño y hora de revelado.
- Límites de peticiones (429): inicio de sesión por IP, subida de fotos por usuario y
  límite general.
- Cuota de espacio por usuario (409 al llenarse).
- CORS cerrado en producción.
- El usuario puede eliminar un rollo o su cuenta completa (rollos, fotos y archivos);
  los JWT de una cuenta eliminada dejan de servir de inmediato.

## Checklist antes de invitar a alguien

- [ ] HTTPS funcionando en el dominio.
- [ ] Variables de entorno puestas; la API arranca y el log dice "App web servida desde…".
- [ ] Origen agregado en Google y amigos como usuarios de prueba.
- [ ] Probado en un iPhone y un Android reales: entrar, tomar fotos, terminar un rollo,
      esperar el revelado (horas reales), ver y descargar.
- [ ] Respaldo automático de la base y las fotos; la clave guardada aparte.
- [ ] Aviso de privacidad visible (pendiente).
