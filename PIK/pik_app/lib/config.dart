/// Configuración de la app.
///
/// La URL de la API se puede cambiar sin tocar el código:
///   flutter run -d chrome --dart-define=API_URL=http://localhost:5292
///   flutter run --dart-define=API_URL=http://192.168.1.50:5292   (teléfono físico)
///
/// En producción la API sirve también la app web desde su mismo dominio, así que se
/// compila con API_URL vacío (lo hace publicar.ps1) y la app llama a su propio origen.
class Config {
  static const apiUrl = String.fromEnvironment(
    'API_URL',
    defaultValue: 'http://localhost:5292',
  );

  /// URL base para las peticiones. Vacía = el mismo origen de la página (solo tiene sentido
  /// en web: Uri.base es la dirección de la página, p. ej. https://pik.ejemplo.com).
  static String get urlApi => urlApiPara(apiUrl, Uri.base);

  /// Separada de [urlApi] para poder probarla sin compilar con otro --dart-define.
  static String urlApiPara(String configurada, Uri pagina) {
    if (configurada.isNotEmpty) return configurada;
    return pagina.origin;
  }

  /// Client ID de OAuth de tipo "Aplicación web" (Google Cloud → Credenciales).
  /// Lo usan las tres plataformas:
  ///  - web: es el clientId del botón de Google.
  ///  - Android/iOS: es el serverClientId, así el ID token sale emitido para ESTE id
  ///    (su "aud"), que es el que valida el backend (Google:ClientIds en appsettings.json).
  /// No es secreto: va dentro de la app. Pégalo en defaultValue o usa --dart-define.
  static const googleClientIdWeb = String.fromEnvironment(
    'GOOGLE_CLIENT_ID_WEB',
    defaultValue: '927237498082-hj00b2snaesb58rabhs4a4ap9qop77dt.apps.googleusercontent.com',
  );

  /// Client ID de OAuth de tipo "iOS". Solo hace falta para correr en iPhone.
  static const googleClientIdIos = String.fromEnvironment(
    'GOOGLE_CLIENT_ID_IOS',
    defaultValue: '',
  );
}
