# PIK — Proyecto de estadía

App móvil que simula una cámara analógica con **revelado diferido**: el usuario toma fotos en un
rollo y no puede verlas hasta que el rollo se "revela" tras un tiempo.

- `Pik.Api/` — backend ASP.NET Core 10 Web API + EF Core 10 + SQLite (probado: 41 pruebas).
- `Pik.Api.Tests/` — pruebas del backend (xUnit + `WebApplicationFactory`).
- `pik_app/` — app Flutter (Android, iOS y web; hoy se prueba en Chrome). 47 pruebas.
- `DESPLIEGUE.md` + `publicar.ps1` — cómo publicar (API + app web en un solo dominio).

El autor es estudiante de Ingeniería de Software: **responder y explicar en español**, diciendo qué
se hace y por qué. El autor hace los commits él mismo: **no hacer commit** salvo que lo pida.

**Estado (nov 2026):** funcionalmente completa y preparada para producción (paso 1). Siguiente:
**paso 2, desplegar** en un servidor con HTTPS y dominio (el autor está eligiendo dónde; ver
GitHub Student Developer Pack), probar en su iPhone y luego invitar a 3–5 amigos como usuarios
de prueba de Google.

## Reglas de negocio

- **Cuentas solo con Google** (no hay contraseñas ni registro propio). La app obtiene un ID token
  de Google, el backend lo valida CON GOOGLE y emite nuestro JWT. El usuario se identifica por el
  `sub` de Google (`Usuario.GoogleId`), no por el correo. Primera vez → se crea la cuenta con un
  nombre de usuario automático del correo ("jesus.ramos", "jesus.ramos2"...). Si ya existe una
  cuenta con ese correo: se vincula **solo si Google verificó el correo** (`email_verified`); si
  no, 409. Un correo ya vinculado a otra cuenta de Google tampoco se puede tomar (409).
- Un rollo se crea eligiendo **primero el filtro** (`Original`, `BlancoNegro`, `RedBlue`) y
  **después la capacidad** (6, 12 o 24 fotos). Filtro y capacidad no cambian después.
- Cada rollo tiene un **título** (máx. 40). Opcional al crear: vacío → "Rollo N" (N = rollos que
  el usuario ha creado + 1). Es lo **único** que se puede cambiar después (en cualquier estado).
- Tiempo de revelado según la **capacidad** (no las fotos tomadas): 6 = 3 h, 12 = 6 h, 24 = 12 h.
- Estados: `Activo → EnCola → Revelando → Revelado`.
- Máximo **1 rollo Activo** por usuario y máximo **2 Revelando** a la vez; los demás esperan
  `EnCola` y avanzan solos (por orden de `FechaCierreUtc`). Un rollo de la cola empieza a
  revelarse cuando **se liberó el lugar** (fin del rollo que terminó), no cuando corre el worker:
  tras un apagón del servidor la cola no se retrasa y puede revelarse en cadena. Un rollo cuyo
  tiempo ya pasó no ocupa lugar aunque el worker aún no lo marque (también al cerrar). Constantes en
  `ReglasRollo.MaxRollosActivos` (1) y `ReglasRollo.MaxRollosRevelando` (2).
- El rollo se cierra al llenarse (automático al subir la última foto) o manualmente (mínimo 1 foto).
- Un rollo se puede **eliminar en cualquier estado** (con sus fotos). Si se estaba revelando, el
  siguiente de la cola empieza **en ese momento**, nunca antes. El usuario puede **eliminar su
  cuenta** completa (rollos, fotos, archivos); sus JWT dejan de servir de inmediato.
- **Cuota** de espacio por usuario: 1 GB (original + revelada de todas sus fotos).
- Cada foto se guarda **dos veces**: la **original** (sin filtro, se conserva siempre) y la
  **revelada** (con el look del rollo). La app la revela **al capturar** con PikEngine y sube las
  dos; el servidor las guarda bloqueadas. Así no importa si la app está cerrada cuando se cumple
  el tiempo: el "revelado" del servidor solo cambia el estado y desbloquea por la hora.
- Las fotos están bloqueadas hasta el revelado; el servidor lo valida con la hora
  (`FechaFinReveladoUtc`), no solo con el estado (`RolloService.EstaRevelado`).
- **Privacidad:** ninguna copia de la foto en el teléfono antes del revelado; en el servidor, las
  fotos están **cifradas** (AES-256-GCM) y solo salen por el endpoint que valida dueño y hora.
- Fechas siempre en **UTC con `DateTime`** (no `DateTimeOffset`: el proveedor SQLite de EF Core no
  puede compararlas/ordenarlas en consultas). `PikDbContext` aplica convertidores que marcan
  `Kind = Utc` al leer.
- Las reglas se validan **siempre en el servidor**; la app solo las refleja.

## Backend (Pik.Api)

### Program.cs

- SQLite: la ruta relativa `Data Source=pik.db` se resuelve contra `ContentRootPath`, igual que las
  fotos (si no, con `--contentRoot` se creaba un pik.db vacío en otra carpeta).
- **Migraciones automáticas al arrancar** (`Database.Migrate()`; registra la ruta de la base en el log).
- JWT Bearer (`MapInboundClaims = false`, claims `sub`, `email`, `nombre_usuario`; dura 24 h).
  `OnTokenValidated` rechaza el JWT si el usuario ya no existe → cuenta eliminada = 401 de inmediato.
- Enums como texto en JSON (`JsonStringEnumConverter`). OpenAPI en desarrollo.
- **CORS** (política `PikApp`): `Cors:Origenes` si se configura; si no, abierto en Development
  (flutter run en :7357 → API en :5292) y **cerrado en Production** (la app web se sirve desde el
  mismo dominio).
- **Rate limiting** (`Services/LimitesOptions.cs`, sección `Limites`; 429 + `Retry-After` +
  `{ "mensaje" }`): global 300/min por usuario o IP; política `login` 10/min por IP
  (`POST /api/auth/google`); política `subida` 30/min por usuario (subir fotos).
  `UseRateLimiter` va después de `UseAuthentication` (para limitar por usuario). Detrás de un
  proxy hace falta `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` para ver la IP real.
- **App web servida por la API** (`Services/AppWeb.cs`): si existe `AppWeb:Ruta/index.html`
  (`app_web/`, ignorada por git, la llena `publicar.ps1`), `UseDefaultFiles` + `UseStaticFiles`
  antes de los límites, con tipos para `.frag`/`.cube`/sin extensión y `Cache-Control: no-cache`
  en todo (main.dart.js no cambia de nombre entre versiones; el navegador revalida con 304).
  Rutas `/api/*` inexistentes siguen dando 404. Flutter web usa URLs con `#`: no hace falta fallback.
- Orden del pipeline: HttpsRedirection → AppWeb → CORS → Authentication → RateLimiter →
  Authorization → Controllers.

### Controllers

- `AuthController` — `POST /api/auth/google` (`{ "idToken" }` → `AuthRespuesta` con nuestro JWT;
  401 token inválido, 409 regla de vinculación, 503 sin configurar o sin conexión con Google),
  `GET /api/auth/yo`, `DELETE /api/auth/yo` (eliminar cuenta → 204). Ya no existen `/registro`
  ni `/login` (se eliminó `PasswordHash`).
- `RollosController` (`[Authorize]`) — `POST /api/rollos`, `GET /api/rollos[?estado=]`,
  `GET /api/rollos/{id}`, `PATCH /api/rollos/{id}` (renombrar: `{ "titulo" }`),
  `POST /api/rollos/{id}/cerrar`, `DELETE /api/rollos/{id}` (→ 204). El rollo de otro usuario
  responde 404 (no se revela que existe).
- `FotosController` (`[Authorize]`) — `POST /api/rollos/{id}/fotos` (multipart: `id` (GUID
  generado por la app; reenviar el mismo id → 200 sin duplicar), `archivo` (original),
  `revelada`, `ancho`, `alto`, `fechaCapturaUtc`; JPG/PNG ≤ 15 MB cada una),
  `GET /api/rollos/{id}/fotos` (`urlArchivo` = revelada, `urlOriginal`; lista vacía
  + `bloqueado` + `segundosRestantes` antes del revelado), `GET /api/fotos/{id}/archivo`
  (revelada; `?version=original` para la original; **423 Locked** las dos si no está revelada;
  `?descargar=true` para descarga; `Cache-Control: no-store`). Fotos viejas sin revelada → la original.

### Services

- `RolloService` — concentra las reglas: crear, renombrar, agregar foto (idempotente por id;
  valida la **cuota** `Almacenamiento:CuotaMegasPorUsuario` = 1024 MB, 0 = sin límite → 409
  "límite de espacio"), cerrar, **eliminar** (primero la base, luego los archivos; si se estaba
  revelando corre `ProcesarReveladosAsync`: un lugar libre sin rollo que lo liberara cuenta como
  libre "ahora") y procesar revelados (cola con `PriorityQueue` de horas en que se liberó cada
  lugar). Usa transacciones (sin anidar, SQLite no lo permite). Errores de regla →
  `ReglaNegocioException` → el controlador responde **409** con `{ "mensaje": "..." }`.
- `ReveladoWorker` (`BackgroundService`) — cada `IntervaloRevisionSegundos` (30) termina revelados
  vencidos, crea la `Notificacion` y avanza la cola. Corre una vez al arrancar.
- `CuentasService` — `IniciarConGoogleAsync`: buscar por `GoogleId` → vincular por correo
  verificado → crear (`NombreBase`: parte del correo antes de @, sin acentos, a-z 0-9 . _, mín. 3;
  `NombreDisponibleAsync` agrega 2, 3...). `EliminarAsync`: borra el usuario (cascada en la base:
  rollos, fotos, dispositivos, notificaciones) + `IAlmacenamientoFotos.EliminarUsuario`.
- `ValidadorGoogle` (`IValidadorGoogle`): `GoogleJsonWebSignature.ValidateAsync` (paquete
  `Google.Apis.Auth`) valida firma con las llaves de Google, emisor, vencimiento y que `aud`
  sea uno de `Google:ClientIds` (appsettings.json; el Client ID **web**, no es secreto).
- `TokenService` (JWT; `ObtenerUsuarioId()` lee el `sub`).
- `AlmacenamientoLocal` (`IAlmacenamientoFotos`: `GuardarAsync`, `AbrirLectura`, `Eliminar`,
  `EliminarUsuario`) envuelto por **`AlmacenamientoCifrado`** (ver abajo). `RutasFotos.Relativa`
  es el único formato de ruta.
- `AppWeb`, `LimitesOptions` (ver Program.cs).

### Datos

- `Models/` — `Entidades.cs` (Usuario, Rollo, Foto, Dispositivo, Notificacion), `Enums.cs`,
  `ReglasRollo.cs` (constantes y tiempos de revelado). `Dispositivo` y `Notificacion` existen
  para las notificaciones push (FCM, pospuestas): el backend ya crea la `Notificacion` al revelar,
  pero nadie la envía todavía.
- `Contracts/Dtos.cs` — DTOs (records). Nunca se exponen entidades. Errores: `ErrorRespuesta(Mensaje)`.
- Migraciones EF en `Migrations/`: `Initial`, `TituloRollo` (agrega `Titulo` y numera los rollos
  existentes con SQL), `FotoRevelada` (`RutaRevelada`, tipo y tamaño de la revelada),
  `LoginGoogle` (`GoogleId` único, quita `PasswordHash`; reconstrucción de tabla SQLite con
  `PRAGMA foreign_keys=0`). La API las aplica sola al arrancar; `dotnet ef database update` es
  opcional. Si la API está corriendo (exe bloqueado), usar `--configuration Release`.
- Fotos en `almacenamiento/fotos/{usuarioId}/{rolloId}/{fotoId}.jpg` (original) y
  `{fotoId}_revelada.jpg` (`Foto.RutaArchivo` / `Foto.RutaRevelada`): solo GUIDs, **fuera de
  wwwroot**, nunca servidas como archivos estáticos.
- **Fotos cifradas en reposo con AES-256-GCM** (`Services/AlmacenamientoCifrado.cs`): decorador
  de `IAlmacenamientoFotos` (RolloService y controladores no lo notan). Archivo = `"PIK1"` |
  versión de clave (1) | nonce aleatorio (12) | cifrado | tag (16); AAD = encabezado + ruta
  relativa, así un archivo movido o alterado no se descifra (`InvalidDataException` → 500). No se
  aceptan archivos en claro. Clave: `Almacenamiento:ClaveCifrado` (32 bytes Base64). Sin clave
  válida la API **no arranca** (`ClaveFotos.Desde`). Si se pierde la clave, se pierden las fotos.
  (El 27-nov-2026 se borraron las fotos, rollos y notificaciones viejas sin cifrar; se conservaron
  los usuarios. Respaldo en `%TEMP%\pik_respaldo_antes_cifrado.db`.)
- Ignorados por git (`Pik.Api/.gitignore`): `bin/`, `obj/`, `pik.db*`, `almacenamiento/`,
  `prueba.jpeg`, `appsettings.Development.json`, `app_web/`. En la raíz: `publicacion/`.

### Configuración

- `appsettings.json`: `ConnectionStrings:Pik`, `Google:ClientIds`, `Jwt` (Issuer, Audience,
  ExpiracionMinutos 1440; **sin Key**), `Almacenamiento` (RutaFotos, CuotaMegasPorUsuario),
  `Limites`, `Cors:Origenes` (vacío), `AppWeb:Ruta` (`app_web`), `Revelado` (MinutosPorHora 60,
  IntervaloRevisionSegundos 30).
- `appsettings.Development.json` (ignorado por git): solo `Revelado:MinutosPorHora` = **1** (cada
  "hora" dura 1 minuto: un rollo de 6 se revela en 3 min) y logging.
- **Claves en `dotnet user-secrets`** (`UserSecretsId` en el csproj; se guardan en
  `%APPDATA%\Microsoft\UserSecrets\`, fuera del proyecto): `Jwt:Key` y
  `Almacenamiento:ClaveCifrado`. **Ninguna clave en la carpeta del proyecto.** user-secrets solo
  se carga en Development; en producción son variables de entorno (`Jwt__Key`,
  `Almacenamiento__ClaveCifrado`). En otra PC hay que crearlas.
- Corre en **http://localhost:5292** (perfil `http`). Pruebas manuales en `Pik.Api.http`
  (1-2 login con Google, rollos, fotos, 12 eliminar rollo, 13 eliminar cuenta).

### Despliegue

- `DESPLIEGUE.md`: variables de entorno, proxy HTTPS (Caddy), Google, respaldos, checklist.
- `publicar.ps1` (raíz): `flutter build web --release --dart-define=API_URL=` →
  `Pik.Api/app_web` → `dotnet publish` a `publicacion/`; quita pik.db, almacenamiento y
  appsettings.Development.json. El csproj incluye `app_web\**` solo al publicar (`Content Remove`
  + `Include`: el SDK web ya incluía sus .json → NETSDK1022). Probado en modo Production en :8080.

Comandos:

```powershell
cd Pik.Api
dotnet build
dotnet run --launch-profile http
dotnet ef migrations add <Nombre>   # tras cambiar entidades
dotnet ef database update            # opcional: la API también migra al arrancar
dotnet user-secrets list             # Jwt:Key y Almacenamiento:ClaveCifrado (en otra PC: crearlas)
cd ../Pik.Api.Tests
dotnet test                          # -c Release si la API está corriendo (exe bloqueado)
cd ..
.\publicar.ps1                       # publicación para el servidor en .\publicacion
```

### Pruebas del backend (`Pik.Api.Tests/`, 41)

- `FabricaPik` levanta la API con base SQLite y carpeta de fotos **temporales**, clave de prueba,
  límites altísimos y sin app web (variables de entorno; nunca toca `pik.db` ni
  `almacenamiento/`) y un `ValidadorGoogleFalso`. Como las variables de entorno son globales, las
  clases de prueba **no corren en paralelo** (`Configuracion.cs`).
- `FabricasEspeciales.cs`: `FabricaLimitada` (3 logins/min) y `FabricaProduccion` (entorno
  Production, app web falsa, cuota ~52 bytes). `Ayudas.cs`: entrar, crear rollo, subir foto, cerrar.
- `AuthGoogleTests` (crear, vincular, 409, nombres), `ValidadorGoogleTests` (validador real:
  rechaza un token falsificado con otra llave; necesita internet), `CifradoFotosTests` (en disco
  no hay JPEG; byte alterado o archivo movido → falla; clave inválida → no arranca; endpoint
  descifra), `EliminarTests` (rollo y archivos, rollo de otro → 404, cola tras borrar uno
  Revelando, cuenta + token 401, CORS en desarrollo), `ProduccionTests` (app web, no-cache,
  archivos raros, CORS cerrado, cuota) y `LimitesTests` (429 con mensaje y Retry-After).

## App (pik_app)

### Base

- Paquetes: `http`, `http_parser`, `provider`, `flutter_secure_storage`, `camera`, `image`, `gal`,
  `web`, `path_provider`, `image_picker` (laboratorio), `google_sign_in`, `google_sign_in_web`.
- En Flutter 3.50 la plantilla usa `package:material_ui/material_ui.dart` (Material separado del
  framework; no re-exporta `dart:ui` ni `flutter/services.dart`).
- `lib/config.dart` — URL de la API con `--dart-define=API_URL=...` (por defecto
  `http://localhost:5292`; emulador Android `http://10.0.2.2:5292`; teléfono físico, la IP de la
  PC). **`API_URL` vacío** (producción, `publicar.ps1`) → `Config.urlApi` usa el origen de la
  página (`Uri.base.origin`): la API sirve la app en su mismo dominio. Client IDs de Google:
  `googleClientIdWeb` (el web, ya puesto en `defaultValue`) y `googleClientIdIos` (vacío).
- `lib/api/api_client.dart` — agrega el JWT, convierte errores en `ApiException(statusCode,
  mensaje)`; `get`, `getBytes`, `post`, `patch`, `delete`, `postArchivos`.
- `lib/models/modelos.dart` — espejo de los DTOs (enums con su texto `api`).
- `lib/services/` — `AuthService` (ChangeNotifier; `entrarConGoogle(idToken)`, `eliminarCuenta`,
  `cerrarSesion`; guarda NUESTRO JWT en `flutter_secure_storage`, nunca el token de Google),
  `RollosService`, `FotosService`, y **`MisRollos`** (ChangeNotifier con la lista de rollos y el
  `activo`, compartido por la cámara y la galería; refresca cada 30 s; `crear`, `cerrar`,
  `renombrar`, `eliminar`). `MisRollos` se crea en `InicioScreen` (vive mientras hay sesión), así
  que las **rutas** que se abren encima (`NuevoRolloScreen`, `GaleriaScreen`, panel, diálogos) no
  lo heredan: se les pasa por parámetro.
- `lib/utils/formato.dart` — `formatearDuracion`, `formatearDia` ("24 NOV 2026"), `formatearFecha`.

### Inicio de sesión con Google

- `screens/login_screen.dart` (no hay pantalla de registro; mismo cuerpo metálico: logo
  `assets/iconos/logo.png` (170 px, `LoginScreen.rutaLogo`; respaldo: rollo + "PIK" grabado) y
  el botón de Google dentro de un `PanelHundido`).
- `services/inicio_google.dart` envuelve `google_sign_in` 7 (`initialize` una vez; el ID token
  llega por `authenticationEvents`). Web: Google **solo permite su botón oficial** (`renderButton`,
  `widgets/boton_google_web.dart`); Android/iOS: botón propio que llama a `authenticate()`
  (`boton_google_movil.dart`); export condicional en `widgets/boton_google.dart`. En móvil el
  Client ID web se usa como `serverClientId` para que el `aud` sea el web.
- En web la app debe correr en un **puerto fijo** registrado en Google:
  `flutter run -d chrome --web-port 7357`. Al cerrar sesión también se hace `signOut` en Google.

### Navegación y pantallas

- `InicioScreen` = `PageView` de 2 páginas → **[cámara (`camara_screen.dart`)] ⇄ deslizar ⇄
  [Mis rollos (`rollos_screen.dart`)]**; también hay botones para ir y volver, y "atrás" en
  Android regresa a la cámara.
- **Cámara** (pantalla principal): arriba "PIK" grabado, panel hundido con título del rollo +
  contador "07 / 12" (ámbar, tipo LED) y botón de galería (`assets/iconos/galeria.png`); al
  centro la ventana del visor (panel hundido) con la **retícula**; abajo izquierda flash (solo
  móvil) y cambiar cámara, centro obturador (anillo grafito + botón cromado), derecha el **rollo
  activo** en un compartimento hundido con el número de fotos restantes (sin rollo: `vacio.png`
  → `NuevoRolloScreen`). La cámara se apaga cuando no se ve (`visible`) y la página se conserva
  (keep-alive).
- **Panel del rollo** (`widgets/panel_rollo.dart`; tocar el rollo en la cámara, o un rollo del
  cuarto oscuro, o mantener presionado cualquiera): info, **Terminar rollo** (cierre manual,
  ≥ 1 foto), cambiar título y **Eliminar rollo** (confirmación con texto según el estado).
- **Mis rollos** (`rollos_screen.dart`): mismo cuerpo metálico, botón `assets/iconos/camara.png`
  para volver, "MIS ROLLOS" grabado, menú ⋮ (usuario, **Cerrar sesión**, **Eliminar mi cuenta**:
  hay que escribir ELIMINAR). Dos `PanelHundido`: **En el cuarto oscuro** (lista: Revelando por
  fin más próximo con barra de avance y "FALTAN 2h 05m", luego EnCola) y **Revelados** (cuadrícula
  tipo mochila, `SliverGridDelegateWithMaxCrossAxisExtent` 190 px: icono, título, filtro · fotos
  y "REVELADO / 24 NOV 2026" = `fechaFinRevelado`, el más reciente primero). El rollo **Activo
  no aparece** (se maneja desde la cámara). Un Revelando con la hora cumplida cuenta como
  revelado (el servidor valida por la hora). Un `Timer` de 30 s redibuja la cuenta regresiva.
  Tocar un revelado abre `galeria_screen.dart` (cuadrícula) → `visor_foto_screen.dart`
  (PageView + zoom + descargar).
- `NuevoRolloScreen`: filtro → capacidad + título opcional (el hint muestra el "Rollo N").
  (Esta pantalla, la galería y el visor aún tienen el tema oscuro original, sin metal.)

### Cámara y revelado al capturar

- La foto **no se muestra** al tomarla y el **visor no muestra filtro** (como una cámara de
  rollo). Una foto a la vez, con el obturador bloqueado ("Avanzando…"):
  capturar → `prepararOriginal` (`lib/fotos/preparar_foto.dart`, en `compute`: endereza por EXIF,
  reduce a 1920 px, JPEG q90 sin EXIF/GPS, **sin tocar colores**) → `id = nuevoIdFoto()` →
  `Revelador.revelar` (`services/revelador.dart`: PikEngine cargado una vez, provisto en
  `main.dart`; `Revelador.presetDe` es el único mapeo `FiltroRollo → FilmFilter`) →
  `FotosService.subir` (`FotoParaSubir`: original + revelada + id). Si falla la red, la foto queda
  pendiente y se reintenta con el **mismo id**; un 409 recarga los rollos. Si el revelado falla,
  no se sube nada. Al llenarse, la API cierra el rollo y la app avisa (Revelando o EnCola).
- **Ninguna copia en el teléfono antes del revelado:** `takePicture()` deja la captura en bruto
  (con EXIF/GPS) en un archivo temporal que el plugin nunca borra (Android `getCacheDir()/CAP*.jpg`,
  iOS `tmp/camera/pictures/CAP_*`). `fotos/borrar_captura.dart` (export condicional) la borra justo
  después de leerla (en web libera la URL `blob:`), y `limpiarCapturasViejas()` borra restos al
  abrir la cámara. No hay base local ni caché en disco; la foto pendiente de subir vive solo en
  memoria (se pierde si se cierra la app: decisión consciente para no dejar copias).
- La vista previa (`CameraPreview`) es un `AspectRatio` con la proporción real de la cámara dentro
  de `Center` (se adapta a 4:3, 16:9, frontal/trasera y a la rotación). La retícula es
  `Positioned.fill` en el mismo `Stack`, así que siempre mide lo que la vista previa. El marco de
  esquinas es una **guía** (margen 7 %): la foto incluye toda la vista previa.
- Flash oculto en web: las webcams no tienen "torch" y activarlo puede hacer fallar la foto.
- Permisos: Android lo declara el plugin `camera`; iOS `NSCameraUsageDescription` en Info.plist.
  `enableAudio: false` para no pedir micrófono.

### Diseño (cuerpo de cámara)

- `widgets/cuerpo_camara.dart`: `CuerpoMetalico` (metal cepillado gris claro:
  `assets/texturas/metal.png`, 512 px repetible, generada con numpy/scipy + degradado de brillo),
  `PanelHundido` (panel oscuro con bisel y sombra interior dibujada con degradados DEBAJO del
  contenido; Flutter no tiene sombras interiores), `TextoGrabado` (letras grabadas: oscuras con
  brillo de 1 px abajo) y `ReticulaVisor` (CustomPainter: esquinas de marco, marcas de tercios y
  centro, círculo de imagen partida + anillo de microprismas, ~50 % de opacidad con sombra tenue;
  en `RepaintBoundary`).
- Lo usan la cámara, Mis rollos y el login. Colores en `theme.dart` (`colorAcento` ámbar,
  `colorMetal`, `colorPanel`, `colorGrafito`). Barra de estado oscura (`SystemUiOverlayStyle.dark`).
- **Tipografía**: Archivo (OFL, `assets/fuentes/` con `OFL.txt`), instancias fijas generadas de la
  fuente variable con fontTools (un archivo por peso, para que el peso se respete en todas las
  plataformas). `fuenteTexto` = Archivo (toda la app, `ThemeData.fontFamily`); `fuenteRotulos` =
  ArchivoExpanded (ancho 125, pesos 700/800) para rótulos, títulos en mayúsculas y contadores. Es
  muy ancha: en celdas angostas, textos en dos líneas.
- **Iconos** (PNG con fondo transparente, del autor): `assets/rollos/` (`original`,
  `blanco_negro`, `red_blue`, `vacio`; 450×450, mismos márgenes) → `IconoRollo`
  (`widgets/tarjeta_rollo.dart`, único widget del archivo; `IconoRollo.rutaDe` es el único
  mapeo; tamaños: cámara 64, Mis rollos 52/96, panel 72, login 150). `assets/iconos/`
  (`galeria.png`, `camara.png`; 36 px, con respaldo al icono de Material si faltaran; `logo.png`
  512 px para el login).
  **Nombres de assets en minúsculas** (Android y web distinguen mayúsculas).

### Galería y descargas

- Las imágenes requieren JWT, así que **no usar `Image.network`**; se bajan con
  `ApiClient.getBytes` y se muestran con `ImagenProtegida` (`Image.memory`). `CacheImagenes`
  (en `fotos_service.dart`) guarda los Future por foto mientras la galería está abierta.
- Descargar: `services/guardar_foto.dart` con export condicional → web: enlace `<a download>`
  con un Blob (paquete `web`); móvil: `Gal.putImageBytes` (nombre sin extensión). Permisos: Android
  `WRITE_EXTERNAL_STORAGE` maxSdk 29 + `requestLegacyExternalStorage`; iOS
  `NSPhotoLibrary(Add)UsageDescription`. La versión móvil aún no se ha probado en un teléfono.

### Motor de revelado (resumen; detalle en la sección de abajo)

- `shaders/pik_develop.frag` (registrado en `flutter: shaders:`), `lib/engine/pik_engine.dart`
  (`PikEngine.load()`, `developBytes`, `develop`), `lib/engine/film_preset.dart`.
- LUTs en `assets/luts/` (strip PNG 1089×33 de un cubo 33³ + `.cube`), generados con
  `tools/generate_lut.py`. `tools/` son herramientas Python (numpy, Pillow, scipy), no parte de la app.
- Web: `_decode` usa `instantiateImageCodecWithSize` (en web `ImageDescriptor` no da medidas) y
  `_encodeJpg` usa `compute` (en web no hay isolates; `Isolate.run` falla).
- Semilla: `semillaDeFoto(id)` (`lib/engine/semilla.dart`) = primeros 8 dígitos hex del GUID
  (estable en web y móvil; no `hashCode`). El shader recibe `(seed % 997) + 0.5`; para el mismo
  grano en preview.py: `--seed` = `(semillaDeFoto(id) % 997) + 0.5` (con `seed = 1`, `1.5`).
  Validado: Flutter vs preview.py difieren en media ~0.26/255 en los tres filtros.
- Laboratorio temporal: `flutter run -d chrome -t lib/main_lab.dart` (`lib/debug/`).

### Pruebas de la app (`test/`, `flutter test`, 47)

- `widget_test` (modelos; sin sesión se ve el login), `auth_google_test` (`entrarConGoogle`,
  409, cerrar sesión), `fotos_service_test` (subida con 2 archivos + id, descarga),
  `galeria_test` (caché de imágenes), `mis_rollos_test`, `pik_engine_test` (el shader sí corre en
  `flutter test`; `PIK_EXPORT=<carpeta>` exporta para comparar con preview.py),
  `revelado_rollos_test` (id/semilla, `prepararOriginal`, `Revelador` con el motor real),
  `borrar_captura_test`, `icono_rollo_test` (cada filtro con su PNG; `galeria.png` y
  `metal.png` existen con su nombre exacto), `rollos_screen_test` (cuarto oscuro ordenado con
  "2h 05m", revelados con fecha, el activo no aparece) y `eliminar_y_config_test`
  (`Config.urlApiPara`, eliminar rollo y cuenta).
- Para revisar un diseño sin abrir la app: prueba temporal con `matchesGoldenFile` +
  `--update-goldens`, cargando las fuentes con `FontLoader` (y `MaterialIcons` desde
  `D:\dev\flutter\bin\cache\artifacts\material_fonts\`); borrarla después.

## Decisiones tomadas (no volver a discutir sin que el autor lo pida)

- **Revelar al capturar** (no en el servidor): el servidor no puede correr el shader; así no
  importa si la app está cerrada cuando se cumple la hora.
- **Solo Google** para las cuentas; vincular por correo solo si Google lo verificó; nombre de
  usuario automático.
- **Visor sin filtro** y la foto no se muestra al tomarla (como una cámara de rollo).
- **Notificaciones push (FCM) pospuestas** (al autor le pareció muy complejo por ahora; no tiene
  Node.js para `flutterfire`). Alternativa simple sin Firebase ofrecida: aviso dentro de la app
  cuando `MisRollos` detecta un rollo recién revelado.
- **Primer despliegue = web** (PWA en Safari/Chrome) servida por la API en un solo dominio; app
  nativa iOS (Apple Developer, TestFlight) después.
- Probar en iPhone requiere HTTPS (cámara del navegador y Google): se hará al desplegar. En
  Android sería posible antes con cable USB + `chrome://inspect` → Port forwarding (7357 y 5292).

## Trampas conocidas

- **Archivos sin salto de línea final**: al agregar líneas con `>>` se pegan a la última
  (pasó con `.gitignore` y casi deja de ignorar `appsettings.Development.json`). Verificar con
  `git check-ignore -v`.
- **Mayúsculas en nombres**: Windows no distingue, Android/web sí, y git (`core.ignorecase=true`)
  no registra un renombrado solo de mayúsculas: usar `git mv`.
- **PowerShell 5.1** lee los `.ps1` sin BOM como ANSI (acentos rotos): guardar en UTF-8 con BOM.
- **`dart format`** reformatea el archivo completo (diffs enormes): darle formato solo a archivos
  nuevos o no usarlo en archivos existentes.
- **Pruebas del backend y variables de entorno**: son globales del proceso; por eso no hay
  paralelismo entre clases y cada fábrica pone todas sus variables en el constructor.
- Si la API está corriendo, el exe está bloqueado: compilar/probar con `-c Release`.

## Entorno

- Windows 11, .NET 10, VS Code. Proyecto en `D:\dev\PM\PIK` (repositorio git en `D:\dev\PM`,
  GitHub, rama `main`).
- Flutter 3.50.1 está en `D:\dev\flutter` (hay otro SDK más viejo, 3.47, en `D:\src\flutter`; no
  usarlo). Si `flutter` no está en el PATH de la terminal, usar `D:\dev\flutter\bin\flutter.bat`.
- Python 3.14 con numpy, scipy, Pillow y fontTools (para `tools/` y para generar assets). No hay
  Node.js.
- Si Windows bloquea `Pik.Api.exe` ("Una directiva de Control de aplicaciones bloqueó este
  archivo"), correr la API con `dotnet bin/Debug/net10.0/Pik.Api.dll` (con
  `ASPNETCORE_ENVIRONMENT=Development` y `ASPNETCORE_URLS=http://localhost:5292`).
- Para probar: terminal 1 `cd Pik.Api; dotnet run --launch-profile http`; terminal 2
  `cd pik_app; flutter run -d chrome --web-port 7357`. Tras agregar assets/fuentes o cambiar
  `config.dart`, detener (`q`) y volver a correr (hot reload no basta).
- Aún no hay teléfono conectado; el autor tiene **iPhone**.
- Google Cloud ("My First Project", Google Auth Platform): pantalla de consentimiento **Externo**
  en modo **Prueba** (solo entran los usuarios de prueba agregados, hasta 100). Client ID **web**
  `927237498082-hj00b2snaesb58rabhs4a4ap9qop77dt.apps.googleusercontent.com` (no es secreto; en
  `config.dart` y `appsettings.json`) con orígenes JS `http://localhost` y `http://localhost:7357`
  (al desplegar: agregar `https://<dominio>`). Client ID **Android** con paquete
  `com.example.pik_app` + SHA-1 del keystore de debug; Client ID **iOS** con bundle
  `com.example.pikApp` (+ URL scheme invertido en Info.plist cuando se pruebe en iPhone).
  Un error `origin_mismatch` = el origen no está en ESE cliente (o Google aún no aplica el cambio).

## Pendiente

- **Paso 2: desplegar** (servidor + dominio + HTTPS; ver `DESPLIEGUE.md`) y probar en iPhone real.
- Aviso de privacidad (LFPDPPP) antes de invitar a otras personas.
- Pantallas que aún no tienen el diseño metálico: nuevo rollo, galería de un rollo, visor.
- Compartir fotos, notificaciones FCM, app nativa iOS/Android, quitar el laboratorio
  (`main_lab.dart`, `lib/debug/`) cuando ya no haga falta.

## Motor de revelado (lib/engine/)

PIK revela fotos con un motor propio en GPU. Pipeline por foto:
LUT 3D (color) → halation (resplandor) → grano gaussiano.

Archivos:
- shaders/pik_develop.frag — shader único: LUT (strip 2D 1089x33) + screen(halation) + grano
- lib/engine/pik_engine.dart — PikEngine: decodifica, arma halation en 2 pases (umbral a
  resolución completa → reducir 1/4 + blur), corre el shader, codifica JPEG con compute()
- lib/engine/film_preset.dart — FilmFilter {original, bw, redBlue} y sus FilmPreset
- assets/luts/*.png|.cube — LUTs generados (no editar a mano)
- tools/generate_lut.py — define cada look como función y genera los LUTs
- tools/preview.py — réplica en Python del shader para ajustar en la compu

Filtros (ya validados, no cambiar el look sin que lo pida):
- original: exposición baja, contraste alto, altas luces cálidas, sombras verde/azul
- redBlue: inspirado en Cinestill 800T, sombras azules, mucho resplandor rojo
- bw: inspirado en Kodak Tri-X 400, altas luces cremosas, sombras profundas

Reglas:
- El orden de uniforms en pik_develop.frag debe coincidir con los índices de
  setFloat/setImageSampler en pik_engine.dart.
- Los valores de cada FilmPreset deben ser iguales a los de tools/preview.py.
- Para cambiar el color de un filtro: editar su look_* en generate_lut.py y
  regenerar con `cd tools && python3 generate_lut.py --out ../assets/luts`.
- La app debe compilar en Android, iOS y web: no usar dart:isolate ni
  ImageDescriptor (usar compute() e instantiateImageCodecWithSize).
- Usar engine.developBytes(bytes, FilmPreset.of(filtro), seed: semillaDeFoto(foto.id));
  el seed estable hace que el grano sea igual si se revela de nuevo. En la app esto lo
  hace `Revelador.revelar` (services/revelador.dart).

Reglas de rollos: 1 rollo activo para tomar fotos, 2 revelando a la vez;
capacidad 6/12/24 fotos con revelado de 3/6/12 h; el filtro se elige al
crear el rollo y es único para todas sus fotos.
