import 'dart:convert';

import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';

import 'package:pik_app/api/api_client.dart';
import 'package:pik_app/config.dart';
import 'package:pik_app/services/auth_service.dart';
import 'package:pik_app/services/mis_rollos.dart';
import 'package:pik_app/services/rollos_service.dart';

http.Response json(Object? cuerpo, [int estado = 200]) => http.Response.bytes(
      cuerpo == null ? [] : utf8.encode(jsonEncode(cuerpo)),
      estado,
      headers: {'content-type': 'application/json; charset=utf-8'},
    );

Map<String, Object?> rollo(String id, String estado) => {
      'id': id, 'titulo': id, 'filtro': 'Original', 'capacidad': 6, 'estado': estado,
      'fotosTomadas': 1, 'fotosRestantes': 5, 'horasRevelado': 3,
      'fechaCreacionUtc': '2026-11-27T10:00:00Z',
    };

void main() {
  setUp(() => FlutterSecureStorage.setMockInitialValues({}));

  group('URL de la API', () {
    test('Con API_URL se usa esa', () {
      expect(Config.urlApiPara('http://localhost:5292', Uri.parse('http://localhost:7357/#/')),
          'http://localhost:5292');
    });

    test('Vacía (producción): el mismo origen de la página, sin ruta ni #', () {
      expect(Config.urlApiPara('', Uri.parse('https://pik.ejemplo.com/#/rollos')), 'https://pik.ejemplo.com');
    });
  });

  test('Eliminar un rollo manda DELETE y lo quita de la lista', () async {
    final peticiones = <String>[];
    final api = ApiClient(client: MockClient((p) async {
      peticiones.add('${p.method} ${p.url.path}');
      if (p.method == 'GET') return json([rollo('a', 'Activo'), rollo('b', 'Revelado')]);
      return json(null, 204);
    }));
    final misRollos = MisRollos(RollosService(api));
    addTearDown(misRollos.dispose);
    await misRollos.cargar();

    await misRollos.eliminar(misRollos.rollos.firstWhere((r) => r.id == 'b'));

    expect(peticiones, contains('DELETE /api/rollos/b'));
    expect(misRollos.rollos.map((r) => r.id), ['a']);
  });

  test('Eliminar la cuenta manda DELETE /api/auth/yo y cierra la sesión', () async {
    final peticiones = <String>[];
    final api = ApiClient(client: MockClient((p) async {
      peticiones.add('${p.method} ${p.url.path}');
      if (p.url.path == '/api/auth/google') {
        return json({
          'token': 'jwt',
          'expiraUtc': '2026-11-28T00:00:00Z',
          'usuario': {'id': 'u1', 'email': 'a@b.com', 'nombreUsuario': 'abc'},
        });
      }
      return json(null, 204);
    }));
    final auth = AuthService(api);
    await auth.entrarConGoogle('token-google');

    await auth.eliminarCuenta();

    expect(peticiones.last, 'DELETE /api/auth/yo');
    expect(auth.autenticado, isFalse);
    expect(api.token, isNull);
    expect(await const FlutterSecureStorage().read(key: 'pik_token'), isNull);
  });

  test('Si eliminar la cuenta falla, la sesión sigue abierta', () async {
    var logueado = false;
    final api = ApiClient(client: MockClient((p) async {
      if (!logueado) {
        logueado = true;
        return json({
          'token': 'jwt',
          'expiraUtc': '2026-11-28T00:00:00Z',
          'usuario': {'id': 'u1', 'email': 'a@b.com', 'nombreUsuario': 'abc'},
        });
      }
      return json({'mensaje': 'Demasiadas solicitudes.'}, 429);
    }));
    final auth = AuthService(api);
    await auth.entrarConGoogle('token-google');

    await expectLater(auth.eliminarCuenta(), throwsA(isA<ApiException>()));
    expect(auth.autenticado, isTrue);
  });
}
