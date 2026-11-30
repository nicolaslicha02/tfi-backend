# Sistema de Gestión y Reservas de Espacios de la Facultad - Backend

Backend desarrollado en **.NET 8** y **ASP.NET Core Web API** con **Entity Framework Core 8** y **PostgreSQL**, diseñado bajo una arquitectura en capas limpia, desacoplada y orientada al dominio (**Clean Architecture**).

---

## 1. Arquitectura de la Solución

La solución `GestionReservas.slnx` se divide en 4 proyectos principales más el proyecto de pruebas de integración:

```text
back-office-tfi/
│
├── docs/
│   ├── COMISIONES_ETAPA1.md                # Contrato de ciclos, materias y comisiones, y actualización de la base
│   ├── COMISIONES_ETAPA2.md                # Contrato del historial de cursantes y actualización de la base
│   ├── COMISIONES_ETAPA3.md                # Contrato de reubicación con vigencia y actualización de la base
│   ├── CREDENCIALES_Y_SETUP.md             # Guía rápida de credenciales, setup y ejemplos JSON
│   ├── DECISIONES_MODELO.md                # Decisiones de diseño e inmutabilidad de auditoría
│   ├── ENDPOINTS.md                        # Contrato completo de los endpoints HTTP
│   ├── ENUNCIADO.md                        # Requisitos, alcance y reglas de negocio
│   ├── Modelado_de_datos_-_DER.pdf         # Documento DER del sistema
│   ├── Peticiones_HTTP.pdf                 # Matriz original de endpoints
│   ├── sql/precheck_etapa1.sql             # Control previo (solo lectura) a la migración de períodos
│   ├── sql/precheck_etapa2.sql             # Control previo (solo lectura) a la migración de cursantes
│   └── historial/
│       └── REVISION_2026-11-14.md          # Informe histórico de revisión técnica (hallazgos ya resueltos)
│
├── src/
│   ├── GestionReservas.Domain/             # Entidades, Enums y catálogo de 15 permisos (PermisosDefinidos)
│   ├── GestionReservas.Application/        # Casos de uso (Features/*), DTOs, validadores, ReservaStateMachine
│   ├── GestionReservas.Infrastructure/     # EF Core 8 + Npgsql, migraciones, DatabaseSeeder, JWT Bearer
│   └── GestionReservas.Api/                # Controllers REST, ExceptionHandlingMiddleware (RFC 7807), CORS, Swagger
│
└── tests/
    └── GestionReservas.Tests/              # Suite de 214 pruebas de integración xUnit (GestionReservasDb_Test)
        ├── Infrastructure/                 # CustomWebApplicationFactory (PostgreSQL GestionReservasDb_Test) y cruces forzados
        ├── AuditoriaEndpointsTests.cs      # Bitácora de auditoría e inmutabilidad
        ├── AuthEndpointsTests.cs           # Login, JWT, /api/auth/me y departamento real
        ├── BloqueosEndpointsTests.cs       # Bloqueos, reservas afectadas y levantamiento
        ├── CalendarioEndpointsTests.cs     # Calendario unificado, cursadas semanales y privacidad
        ├── CiclosYMateriasEndpointsTests.cs # Ciclos, períodos, activación y materias
        ├── ComisionesEndpointsTests.cs     # Carga de comisiones, permisos, concurrencia y eliminación
        ├── OcupacionAcademicaEndpointsTests.cs # Efecto de la carga académica sobre reservas, calendario y espacios
        ├── ConsolidacionAjustesEndpointsTests.cs # Ocupación académica oficial, roles y altas
        ├── ConcurrenciaAcademicaEndpointsTests.cs # Cruces forzados entre operaciones que comparten bloqueos
        ├── CursantesEndpointsTests.cs      # Historial de cursantes, capacidad requerida y concurrencia
        ├── CriteriosAceptacionDefensaTests.cs    # 11 criterios de aceptación explícitos para defensa
        ├── EspaciosEndpointsTests.cs       # CRUD espacios, protección al editar, disponibilidad e incluirBajas
        ├── ReubicacionEndpointsTests.cs    # Reubicación con vigencia, anulación y efecto de las fechas
        ├── ReservasEndpointsTests.cs       # Reservas, máquina de estados, concurrencia, IDOR y permisos
        └── UsuariosAndCatalogosEndpointsTests.cs # Usuarios, contraseñas, permisos, catálogos y CantidadEspacios
```

---

## 2. Requisitos e Instalación

### Prerrequisitos
- **.NET 8 SDK** (o superior con `RollForward=Major` configurado).
- **PostgreSQL 16 / 18** ejecutándose en `localhost:5432`.

### Configuración de User Secrets y Cadena de Conexión
Por seguridad, ni la contraseña de PostgreSQL ni la clave criptográfica de firma JWT (`Jwt:Key`) se almacenan en `appsettings.json`. Configúrelas mediante **User Secrets** desde la raíz del repositorio:

```powershell
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;Port=5432;Database=GestionReservasDb;Username=postgres;Password=postgres" --project src/GestionReservas.Api
dotnet user-secrets set "Jwt:Key" "ClaveSuperSecretaExtremadamenteLargaParaJwtGestionDeEspacios2026!#" --project src/GestionReservas.Api
```

### Configuración de CORS en `appsettings.Development.json`
El backend lee los orígenes habilitados desde la sección `Cors:AllowedOrigins` (habilitando `http://localhost:3000`, `http://localhost:5173` y `http://localhost:4200` en `Development` con `AllowAnyHeader` y `AllowAnyMethod`, y `UseCors` antes de `UseAuthentication`):

```json
{
  "Cors": {
    "AllowedOrigins": [
      "http://localhost:3000",
      "http://localhost:5173",
      "http://localhost:4200"
    ]
  }
}
```

### Migraciones e Inicialización de Base de Datos
```powershell
dotnet ef database update --project src/GestionReservas.Infrastructure --startup-project src/GestionReservas.Api
dotnet run --project src/GestionReservas.Api
```
Al iniciar, `DatabaseSeeder` carga de forma idempotente los 4 roles, 15 permisos, 3 departamentos, 4 tipos de espacio, 8 equipamientos, 6 espacios físicos, 4 usuarios de prueba y la estructura académica 2026 (`CicloLectivo`, `PeriodoLectivo`, `Materia`, `Cursada`, `Comision`, `AsignacionEspacio`). En una base con datos, leer antes la sección "Actualizar la base" de [COMISIONES_ETAPA1.md](docs/COMISIONES_ETAPA1.md) de [COMISIONES_ETAPA2.md](docs/COMISIONES_ETAPA2.md) y de [COMISIONES_ETAPA3.md](docs/COMISIONES_ETAPA3.md).

- **Swagger UI**: `http://localhost:5051/swagger`
- **Health Check**: `http://localhost:5051/health`

---

## 3. Credenciales de Prueba Sembradas (Seed)

| Rol | Nombre Completo | Email | Contraseña | Departamento Asignado | Permisos |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **Administrador** | Administrador General | `admin@facultad.edu.ar` | `Admin123!` | `null` (Global) | Todos (15 permisos) |
| **SecretariaAcademica** | Secretaría Académica | `secretaria@facultad.edu.ar` | `Secretaria123!` | `null` (Global) | Espacios, Reservas, Bloqueos, Catálogos, Auditoría |
| **ResponsableEspacio** | Ing. Carlos Gutiérrez | `responsable.sistemas@facultad.edu.ar` | `Responsable123!` | Depto. de Sistemas e Informática (`Id = 1`) | Espacios, Reservas, Bloqueos y Catálogos (alcance Depto. 1) |
| **Solicitante** | Prof. Martín Pérez | `docente.perez@facultad.edu.ar` | `Docente123!` | Depto. de Ciencias Básicas (`Id = 2`) | `espacios.ver`, `catalogos.ver`, `reservas.solicitar`, `reservas.ver_propias`, `reservas.modificar`, `reservas.cancelar` |

---

## 4. Decisiones de Diseño

1. **Estado `Solicitada` vs `PendienteAprobacion`**: El enumerado `EstadoReserva` conserva el valor `Solicitada` (`1`) por alineación con el dominio del enunciado, pero como el alta de reserva es síncrona dentro de la transacción de `POST /api/reservas`, nunca se persiste `Solicitada`: `ReservaStateMachine.DeterminarEstadoInicial` guarda directamente `PendienteAprobacion` (si requiere revisión) o `Aprobada` (si el solicitante administra el departamento del espacio).
2. **Prioridad de la cursada oficial sobre bloqueos**: Una asignación académica recurrente (`AsignacionEspacio`) representa ocupación oficial fija en las fechas de su período, con el ciclo activo o en preparación, y tiene prioridad sobre los bloqueos eventuales. Tanto `POST /api/reservas` como `POST /api/bloqueos` validan mediante `IDisponibilidadService` y rechazan con `409 Conflict` si existe solape horario con una cursada oficial.
3. **Tres niveles de protección contra doble reserva**:
   - **Bloqueo consultivo transaccional (`pg_advisory_xact_lock`)**: serializa por `espacioId` las operaciones críticas de `CreateReservaAsync`, `UpdateReservaAsync`, `CambiarEstadoReservaAsync` (aprobación), `CrearBloqueoAsync`, `ActualizarEspacioAsync` y `EliminarEspacioAsync`.
   - **Concurrencia optimista (`xmin`)**: mapeada como `RowVersion` en `Reserva`; las modificaciones simultáneas lanzan `DbUpdateConcurrencyException` convertida en `409 Conflict`.
   - **Restricción física en PostgreSQL (`EXCLUDE USING gist`)**: impide a nivel de motor que coexistan dos filas `Aprobada` para el mismo `EspacioId` con rangos `tstzrange(FechaHoraInicio, FechaHoraFin, '[)')` superpuestos.
4. **Evaluación de permisos y alcance departamental**: Los controllers exigen permisos atómicos mediante políticas dinámicas (`[Authorize(Policy = "...")]` sobre los 15 códigos de `PermisosDefinidos`), mientras que los servicios de aplicación aplican las reglas de propiedad (dueño de la reserva/notificación) y alcance departamental (`IEspacioAuthorizationService` verificando `usuario.DepartamentoId`).
5. **Límites de diseño y alcance funcional**:
   - **Gestión académica**: El Administrador gestiona ciclos, períodos y materias; Administrador, Secretaría Académica y Responsable (en su departamento) gestionan comisiones. Corregir una asignación reescribe todo su tramo; para cambiar de aula desde una fecha, Administrador y Secretaría Académica usan la reubicación, que conserva lo anterior.
   - **Historial de cursantes**: `HistorialMatricula` registra cuántos alumnos siguen cursando cada comisión a una fecha. Solo admite altas (`/api/comisiones/{id}/cursantes`). La capacidad requerida de una comisión son los cursantes actuales o, sin historial, los inscriptos.
   - **Responsabilidad sobre espacios**: La autorización de administración se resuelve a nivel departamental (`Usuario.DepartamentoId` alineado al departamento del espacio), no mediante asignación nominal de un usuario por espacio individual.

---

## 5. Reglas de Negocio y Zona Horaria

### 5.1 Regla de Reservas Afectadas por Bloqueo (`POST /api/bloqueos`)
1. **Detección**: Se buscan todas las reservas en estado `Aprobada` o `PendienteAprobacion` en ese espacio que se solapen con el rango (`inicioA < finB AND finA > inicioB`).
2. **Por defecto (`cancelarReservasAfectadas = false`)**: Si existen reservas afectadas, la operación **no crea el bloqueo** y devuelve **HTTP 409 Conflict** incluyendo en la respuesta JSON la propiedad `reservasAfectadas` (`id`, `solicitante`, `fechaHoraInicio`, `fechaHoraFin`, `estado`).
3. **Confirmación (`cancelarReservasAfectadas = true`)**: El cliente envía `reservasConfirmadas` con los IDs mostrados en el `409` y `versionesReservasConfirmadas` con su versión. En una única transacción serializada con `pg_advisory_xact_lock(espacioId)`, el servidor vuelve a obtener las reservas afectadas y compara IDs y versiones. Si la selección no coincide o una reserva cambió, devuelve `409` con la lista actualizada sin crear el bloqueo ni cancelar, auditar o notificar cambios. Si coincide, cancela solo esas reservas, crea el bloqueo, audita y notifica dentro de la transacción.
4. **Sin lista de IDs**: Si `cancelarReservasAfectadas = true` y hay reservas afectadas, enviar una lista ausente o vacía devuelve `409`; nunca se cancelan todas implícitamente. Si no hay reservas afectadas y ambas listas están vacías o ausentes, crea el bloqueo normalmente.
5. **Levantamiento (`DELETE /api/bloqueos/{id}`)**: Elimina el bloqueo y lo audita (`LevantarBloqueo`). **Las reservas que habían sido canceladas NO se restauran automáticamente**, preservando la trazabilidad histórica y las notificaciones ya emitidas.

Ejemplo de confirmación (IDs y versiones copiados de `reservasAfectadas`):

```json
{
  "espacioId": 4,
  "desde": "2026-11-25T12:00:00Z",
  "hasta": "2026-11-25T18:00:00Z",
  "motivo": "Reparación eléctrica de urgencia",
  "cancelarReservasAfectadas": true,
  "reservasConfirmadas": [15],
  "versionesReservasConfirmadas": [{ "id": 15, "version": 8241 }]
}
```

### 5.2 Zona Horaria Institucional y Manejo de Fechas
- La facultad opera en la zona horaria **`America/Argentina/Buenos_Aires`** (UTC-3), centralizada en `DateTimeZoneHelper`.
- Todas las columnas `timestamptz` en PostgreSQL se persisten y consultan en **UTC** (`DateTimeKind.Utc`).
- Las asignaciones académicas recurrentes (`AsignacionEspacio`: `DiaSemana`, `HoraInicio`, `HoraFin`) y las búsquedas de disponibilidad (`Fecha`, `HoraInicio`, `HoraFin`) se convierten entre la hora local de la facultad y UTC mediante `DateTimeZoneHelper.ToUtc` y `DateTimeZoneHelper.ToFacultadLocal`.

### 5.3 Calendario Unificado y Vistas Diaria / Semanal / Mensual
`GET /api/calendario` recibe `desde` y `hasta` obligatorios (`hasta >= desde`, máximo 31 días) y devuelve la lista unificada de `Reserva`, `Bloqueo` y `Cursada` ordenada por `inicio`. Las vistas diaria (1 día), semanal (7 días) y mensual (hasta 31 días) se resuelven parametrizando el intervalo `desde`/`hasta` sin requerir endpoints adicionales.

---

## 6. Ejecución de las Pruebas Automatizadas (xUnit)

La suite de pruebas (`tests/GestionReservas.Tests`) cuenta con **214 tests de integración** que se ejecutan contra una base de datos PostgreSQL aislada (`GestionReservasDb_Test`). Se ejecutan sobre el proyecto de pruebas, porque no todas las versiones del SDK de .NET 8 abren archivos `.slnx`:

```powershell
# Ejecutar toda la suite (214 tests)
dotnet test tests/GestionReservas.Tests

# Ejecutar únicamente los 11 criterios de aceptación de la defensa (Sección 13 del enunciado)
dotnet test tests/GestionReservas.Tests --filter "FullyQualifiedName~CriteriosAceptacionDefensaTests"
```

Por defecto se usa `localhost:5432` con usuario y contraseña `postgres`. Si el PostgreSQL local es distinto, se puede indicar otra conexión; la base debe terminar en `_Test`:

```powershell
$env:GESTIONRESERVAS_TEST_CONNECTION = "Host=localhost;Port=5432;Database=GestionReservasDb_Test;Username=postgres;Password=<contraseña>"
```

### Pruebas de concurrencia
Lanzar dos pedidos a la vez no alcanza para probar un bloqueo: casi nunca se cruzan y la prueba pasa aunque el bloqueo falte. Para eso está `CruzarAsync` (en `AcademicoTestBase`):

1. detiene la primera operación justo antes de confirmar (`PausaAntesDeConfirmar`, un interceptor que solo existe en las pruebas);
2. lanza la segunda y exige que PostgreSQL la muestre esperando a la primera (`pg_blocking_pids`);
3. libera la primera y se verifica que el resultado equivalga a ejecutarlas una detrás de la otra.

Al agregar un bloqueo, conviene quitarlo temporalmente y comprobar que la prueba nueva falla. Las pruebas que solo usan `Task.WhenAll` se conservan como control de que la carga simultánea no produce errores `500` ni datos duplicados, pero no garantizan detectar un bloqueo faltante.

---

## 7. Guion de Demo Paso a Paso (Recorrido de la Sección 14 del Enunciado)

1. **Inicio de Sesión y Perfil (`/api/auth/login` y `/api/auth/me`)**:
   - Loguearse como `docente.perez@facultad.edu.ar` (`Docente123!`) y como `responsable.sistemas@facultad.edu.ar` (`Responsable123!`).
   - Consultar `GET /api/auth/me` con ambos tokens para mostrar los roles, permisos y el departamento real asociado (`usuario.DepartamentoId`).
2. **Consulta de Catálogos y Disponibilidad (`/api/espacios/disponibles`)**:
   - Consultar `GET /api/departamentos`, `GET /api/equipamientos` y `GET /api/tipos-espacio`.
   - Consultar `GET /api/espacios/disponibles?fecha=2026-11-25&horaInicio=18:00&horaFin=21:00&capacidadMinima=60&equipamientoIds=1` (miércoles) $\to$ devuelve `AULA-101` y `AULA-201`.
   - Repetir para el martes `2026-11-24` de `18:00` a `21:00` $\to$ `AULA-101` no aparece disponible porque está ocupada por la cursada oficial `A1011` (Álgebra y Geometría Analítica).
3. **Solicitud de Reserva y Validaciones de Negocio (`POST /api/reservas`)**:
   - Como `docente.perez`, intentar reservar `LAB-SIS-01` (capacidad 32) con `asistentesEstimados = 50` $\to$ **400 Bad Request**.
   - Solicitar `LAB-SIS-01` con `asistentesEstimados = 25` para un miércoles de `10:00` a `12:00` $\to$ **201 Created** en estado `PendienteAprobacion`.
4. **Control de Alcance Departamental y Aprobación (`PATCH /api/reservas/{id}`)**:
   - Como `responsable.sistemas` (Depto. 1), intentar aprobar una reserva de `AULA-201` (Depto. 2) $\to$ **403 Forbidden**.
   - Aprobar la reserva de `LAB-SIS-01` (Depto. 1) con `{ "accion": "aprobar" }` $\to$ **200 OK** (`Estado = "Aprobada"`).
   - Intentar crear o aprobar otra reserva en `LAB-SIS-01` el mismo día de `11:00` a `13:00` $\to$ **409 Conflict**; probar de `12:00` a `14:00` (horario contiguo) $\to$ **201 Created**.
5. **Modificación de Reserva Aprobada (`PUT /api/reservas/{id}`)**:
   - Como `docente.perez`, modificar el horario de la reserva aprobada $\to$ **200 OK** y su estado vuelve automáticamente a **`PendienteAprobacion`**.
6. **Bloqueo con Reservas Afectadas (`POST /api/bloqueos`)**:
   - Como `responsable.sistemas` o `admin`, enviar `POST /api/bloqueos` sobre `LAB-SIS-01` cubriendo el horario de la reserva con `"cancelarReservasAfectadas": false` $\to$ **409 Conflict** devolviendo la lista `reservasAfectadas`.
   - Reenviar con `"cancelarReservasAfectadas": true`, `reservasConfirmadas` y la versión actual devuelta en el `409` $\to$ **201 Created**, la reserva pasa a `Cancelada`, y el docente recibe el aviso en `GET /api/notificaciones?leida=false`. Si la lista o una reserva cambió, revisar y confirmar de nuevo.
7. **Calendario Unificado y Privacidad (`GET /api/calendario`)**:
   - Consultar `GET /api/calendario?desde=2026-11-01T00:00:00Z&hasta=2026-11-30T23:59:59Z` como `docente.perez`: muestra sus propias reservas con detalle completo, las reservas ajenas como `"Ocupado"` sin datos sensibles, los bloqueos como `"Bloqueado"` sin motivo y las cursadas proyectadas en cada martes y jueves del mes.
   - Repetir la consulta como `admin@facultad.edu.ar`: visualiza todos los solicitantes, motivos y observaciones.
8. **Bitácora de Auditoría (`GET /api/auditoria`)**:
   - Consultar `GET /api/auditoria?page=1&pageSize=20` como `admin@facultad.edu.ar` o `secretaria@facultad.edu.ar` para verificar el registro cronológico inverso con usuario, rol histórico, acción, entidad, ID y motivo de todas las operaciones realizadas.
