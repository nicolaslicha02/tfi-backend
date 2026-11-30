# Comisiones, etapa 1: ciclos, materias y carga de comisiones

Contrato para el front. Todas las rutas requieren `Authorization: Bearer <token>`.

> La [etapa 2](COMISIONES_ETAPA2.md) agrega el historial de cursantes y cambia cómo se calcula la capacidad: se usan los cursantes actuales o, sin historial, los inscriptos.
>
> La [etapa 3](COMISIONES_ETAPA3.md) agrega la reubicación con vigencia. Cambia el listado (`asignacionesAnteriores` y fechas por asignación), la lista del `PUT` y el efecto de quitar asignaciones.

**A** = Administrador, **S** = Secretaría Académica (`SecretariaAcademica`), **R** = Responsable (`ResponsableEspacio`, solo su departamento en comisiones).

## Qué cambia para lo que el front ya usa

- `GET /api/comisiones?departamentoId=` y las rutas de asignaciones conservan rutas y campos. Solo se **agregan** campos.
- `horaFin` debe ser menor que `24:00:00`. Antes se aceptaba `1.00:00:00` y rompía el calendario.
- Una comisión no puede tener dos horarios superpuestos (`409` en las rutas de asignaciones).
- Asignar o cambiar de aula exige capacidad suficiente (`409`).
- En toda la API, el `detail` de un `400` trae ahora el mensaje concreto. Antes decía "Se produjeron uno o más errores de validación.".
- Los pedidos con formato inválido responden `400` con `detail` en español. La propiedad `errors` conserva los mensajes técnicos del framework, que **no** conviene mostrar.
- En las rutas de comisiones, los `403` ahora incluyen `ProblemDetails` con `detail`.
- El calendario solo publica cursadas de ciclos activos, en las fechas de su **período** (antes, en las del ciclo).

## Ciclos en preparación y activos

- Un ciclo nuevo nace en preparación (`activo: false`).
- **Sus asignaciones ya ocupan las aulas:** el aula figura como no disponible y no admite reservas ni bloqueos en ese horario.
- El calendario recién muestra esas cursadas al activar el ciclo.
- Al intentar reservar sobre un ciclo en preparación, el `detail` es: "El espacio está tomado por la carga del ciclo lectivo 2027, que todavía está en preparación.".

## Rutas

| Método y ruta | Roles | Éxito |
|---|---|---|
| `GET /api/ciclos-lectivos` | A, S, R | `200` lista |
| `GET /api/ciclos-lectivos/{id}` | A, S, R | `200` |
| `POST /api/ciclos-lectivos` | A | `201` |
| `PUT /api/ciclos-lectivos/{id}` | A | `200` |
| `POST /api/ciclos-lectivos/{id}/activar` (sin cuerpo) | A | `200` ciclo |
| `POST /api/ciclos-lectivos/{id}/desactivar` (sin cuerpo) | A | `200` ciclo |
| `GET /api/materias?departamentoId=` (filtro opcional) | A, S, R (cualquier departamento) | `200` lista |
| `POST /api/materias` | A | `201` |
| `PUT /api/materias/{id}` | A | `200` |
| `GET /api/comisiones?departamentoId=` (obligatorio) | A, S, R | `200` lista |
| `POST /api/comisiones` | A, S, R | `201` comisión |
| `PUT /api/comisiones/{id}` | A, S, R | `200` comisión |
| `DELETE /api/comisiones/{id}` | A, S, R | `204` |
| `GET /api/comisiones/{id}/historial-asignaciones` | A, S | `200` lista |
| `POST /api/comisiones/{id}/asignaciones` | A, S, R | `201` asignación |
| `PUT /api/comisiones/{id}/asignaciones/{asignacionId}` | A, S, R | `200` asignación |
| `DELETE /api/comisiones/{id}/asignaciones/{asignacionId}` | A, S, R | `204` |

Las comisiones exigen además los permisos existentes: `espacios.ver` para consultar y `espacios.editar` para escribir. No hay permisos nuevos.

## Ciclos lectivos

`POST` y `PUT` usan el mismo cuerpo. En el `PUT` van todos los datos.

```json
{
  "anio": 2027,
  "nombre": "Ciclo Lectivo 2027",
  "fechaInicio": "2027-03-01",
  "fechaFin": "2027-11-30",
  "periodos": [
    { "tipo": "PrimerCuatrimestre", "fechaInicio": "2027-03-01", "fechaFin": "2027-07-09" },
    { "tipo": "SegundoCuatrimestre", "fechaInicio": "2027-08-02", "fechaFin": "2027-11-30" },
    { "tipo": "Anual", "fechaInicio": "2027-03-01", "fechaFin": "2027-11-30" }
  ]
}
```

Respuesta (`201`):

```json
{
  "id": 2, "anio": 2027, "nombre": "Ciclo Lectivo 2027",
  "fechaInicio": "2027-03-01", "fechaFin": "2027-11-30", "activo": false,
  "periodos": [
    { "id": 4, "tipo": "PrimerCuatrimestre", "nombre": "1er Cuatrimestre", "fechaInicio": "2027-03-01", "fechaFin": "2027-07-09" },
    { "id": 5, "tipo": "SegundoCuatrimestre", "nombre": "2do Cuatrimestre", "fechaInicio": "2027-08-02", "fechaFin": "2027-11-30" },
    { "id": 6, "tipo": "Anual", "nombre": "Anual", "fechaInicio": "2027-03-01", "fechaFin": "2027-11-30" }
  ]
}
```

Reglas de fechas (`400`):

- El año está entre 2000 y 9998, y coincide con el año de `fechaInicio`.
- El ciclo termina después de empezar, y a más tardar el 31/12 del año siguiente.
- Van los tres períodos, una vez cada uno y dentro del ciclo.
- El 1er cuatrimestre termina antes de que empiece el 2do.
- El anual abarca ambos.

En el `PUT`, estas reglas solo se exigen si cambia alguna fecha. Así se puede renombrar un ciclo migrado, cuyos períodos se superponen.

Conflictos (`409`):

- Año repetido.
- Fechas ampliadas que generan cruces. El `detail` informa hasta cinco.
- En un período iniciado y con comisiones: cambiar el inicio, cambiar el fin si ya terminó, o llevarlo antes de hoy.
- Activar un ciclo activo, o uno con cruces pendientes.
- Desactivar un ciclo en preparación o que ya comenzó.

Puede haber varios ciclos activos. Las fechas determinan cuál está vigente.

## Materias

```json
{ "codigo": "BD-01", "nombre": "Bases de Datos", "departamentoId": 1 }
```

La respuesta es `{ "id", "codigo", "nombre", "departamentoId", "departamentoNombre" }`.

El código se guarda en mayúsculas y es único. Da `409` repetirlo, o cambiar el departamento de una materia con comisiones.

## Comisiones

### Alta y corrección

```json
{
  "materiaId": 3,
  "cicloLectivoId": 2,
  "periodoLectivoId": 4,
  "codigo": "K3051",
  "turno": "Noche",
  "modalidad": "Presencial",
  "alumnosInscriptos": 30,
  "asignaciones": [
    { "espacioId": 4, "diaSemana": "Monday", "horaInicio": "18:00:00", "horaFin": "21:00:00" }
  ]
}
```

| Campo | Valores |
|---|---|
| `turno` | `Mañana`, `Tarde`, `Noche` |
| `modalidad` | `Presencial`, `Virtual`, `Híbrida` |
| `alumnosInscriptos` | de 1 a 100000 |
| `codigo` | hasta 50 caracteres; se guarda en mayúsculas; único dentro de materia y período |
| `asignaciones` | hasta 50 |

Turno y modalidad se aceptan sin distinguir mayúsculas, pero las tildes y la "ñ" son obligatorias. Cualquier modalidad puede quedar sin aula (`SinAsignar`).

En el `PUT` van todos los datos. `asignaciones` funciona así:

| Valor enviado | Efecto |
|---|---|
| Omitido o `null` | No se tocan |
| Lista | Es el conjunto final. Con `id` se corrige, sin `id` se crea, y las que faltan se quitan |
| `[]` | Se quitan todas |

**Atención:** para no perder asignaciones, cada una existente debe ir con su `id`. Sin `id`, se crea una nueva y se quita la anterior.

Todo se guarda en una sola transacción: si algo falla, no cambia nada.

### Respuesta (igual que cada elemento del listado)

```json
{
  "id": 3, "codigo": "K3051", "materiaCodigo": "BD-01", "materiaNombre": "Bases de Datos",
  "departamentoId": 1, "departamentoNombre": "Departamento de Sistemas e Informática",
  "anioCursada": 2027, "periodo": "1er Cuatrimestre", "turno": "Noche", "modalidad": "Presencial",
  "alumnosInscriptos": 30, "estadoAsignacion": "Asignada",
  "asignaciones": [
    {
      "id": 3, "espacioId": 4, "espacioCodigo": "LAB-SIS-01", "espacioNombre": "Laboratorio de Redes y Software",
      "diaSemana": "Monday", "horaInicio": "18:00:00", "horaFin": "21:00:00",
      "capacidadMaxima": 32, "capacidadExcedida": false
    }
  ],
  "materiaId": 3, "cicloLectivoId": 2, "periodoLectivoId": 4,
  "cicloFechaInicio": "2027-03-01", "cicloFechaFin": "2027-11-30",
  "periodoFechaInicio": "2027-03-01", "periodoFechaFin": "2027-07-09",
  "cicloActivo": false, "capacidadExcedida": false
}
```

Campos nuevos: de `materiaId` en adelante, más `capacidadMaxima` y `capacidadExcedida` en cada asignación.

En los datos migrados, `periodo` y `turno` pueden traer textos antiguos. Para editar esas comisiones hay que enviar valores válidos.

Las rutas de asignaciones usan el cuerpo `{ "espacioId", "diaSemana", "horaInicio", "horaFin" }` y devuelven una asignación con la forma de arriba.

### Reglas

- **Cruces:** misma aula, día y horario, con al menos una clase todavía no terminada en fechas compartidas. Se comparan comisiones de cualquier ciclo, reservas **aprobadas** y bloqueos. Dos cuatrimestres pueden compartir aula; la anual ocupa ambos.
- **Reservas pendientes:** no impiden asignar. Después no se pueden aprobar.
- **Capacidad:** se exige al asignar o cambiar de aula, según la [capacidad requerida](COMISIONES_ETAPA2.md#cambios-en-reglas-de-la-etapa-1). Si una corrección o una carga válida supera la del aula, se guarda y queda `capacidadExcedida: true`.
- **Cambio de materia, ciclo o período:** solo antes del inicio del período y sin cursantes.
- **Eliminación:** solo antes del día de inicio del período y sin registros de cursantes. Una comisión creada después del inicio no se puede eliminar; para liberar el aula se quita su asignación.
- **Responsable:** necesita permiso sobre el aula actual para cambiarla o quitarla, y sobre la nueva para asignarla. Si Secretaría movió una asignación a otro departamento, puede corregir otros datos siempre que la envíe sin cambios (o que omita `asignaciones`). Recibe `403` al quitarla, moverla, cambiar el período o eliminar la comisión.

### Historial de asignaciones (A, S)

```json
[
  {
    "fechaHora": "2026-11-30T02:55:38.701976Z",
    "accion": "AsignarEspacioComision",
    "usuarioId": 3,
    "usuarioNombre": "Ing. Carlos Gutiérrez (Responsable Sistemas)",
    "rol": "ResponsableEspacio",
    "detalle": "Comisión #3; asignación #3 asignada: aula LAB-SIS-01 (#4), lunes 18:00-21:00."
  }
]
```

- `accion` puede ser `AsignarEspacioComision`, `ReasignarEspacioComision` o `QuitarEspacioComision`.
- Sigue disponible aunque se hayan eliminado las asignaciones o la comisión.
- De los eventos anteriores a esta versión solo aparecen los de asignaciones que todavía existen. En ellos `usuarioNombre` es el nombre actual y `rol` es `null`.
- No hay evento de creación de la comisión. Si se creó con aulas, el evento de asignación muestra quién las asignó en ese momento.

## Protección de espacios

`DELETE /api/espacios/{id}` y `PUT /api/espacios/{id}` responden `409` si el espacio tiene comisiones con clases en curso o futuras y se intenta:

- darlo de baja;
- pasarlo a `FueraDeServicio`;
- reducir su capacidad por debajo de la que requiere alguna.

Editar otros datos sigue permitido.

## Errores

Siempre `ProblemDetails`; el campo para mostrar es `detail`. El `401` por token ausente o vencido no cambia (sin cuerpo).

| Código | `detail` de ejemplo |
|---|---|
| `400` | "El turno debe ser uno de estos valores: Mañana, Tarde, Noche. La cantidad de inscriptos debe estar entre 1 y 100000." |
| `400` | "La solicitud tiene datos faltantes o con formato inválido. Revisá: materiaId." |
| `400` | "La hora de fin debe ser posterior a la de inicio y anterior a las 24:00." |
| `403` | "Solo el Administrador puede gestionar ciclos lectivos." |
| `403` | "No puede asignar, cambiar ni quitar el aula AULA-201 porque pertenece a otro departamento." |
| `404` | "No se encontró la materia indicada." |
| `409` | "Ya existe la comisión 'K3051' en esa materia y período." |
| `409` | "El aula LAB-SIS-01 tiene capacidad para 32 personas y la comisión requiere 90." |
| `409` | "El espacio ya tiene una comisión asignada en ese día y horario (primer cruce el 2027-03-01)." |
| `409` | "El espacio tiene una reserva o bloqueo incompatible el 2027-05-10." |
| `409` | "No se puede eliminar la comisión porque su período ya comenzó." |
| `409` | "No es posible dar de baja el espacio porque tiene comisiones con clases en curso o futuras: K3051 (2027). Primero hay que reubicarlas o quitar sus asignaciones." |

## Actualizar la base

Migración: `20261130024915_AddPeriodosLectivos`.

1. Hacer un backup:
   ```bash
   pg_dump -Fc -h localhost -U postgres -d GestionReservasDb -f antes_etapa1.dump
   ```
2. Confirmar qué migraciones figuran aplicadas. `AddComisionModalidad` está escrita a mano y hay bases que podían tener la columna de antes:
   ```bash
   dotnet ef migrations list --project src/GestionReservas.Infrastructure --startup-project src/GestionReservas.Api
   ```
3. Ejecutar el control previo, que solo lee datos:
   ```bash
   psql -h localhost -U postgres -d GestionReservasDb -f docs/sql/precheck_etapa1.sql
   ```
   - Las filas `BLOQUEA` hay que corregirlas antes. Con ellas, la migración se detiene sin cambiar nada.
   - Revisar la fila de **ciclos inactivos no finalizados con asignaciones**, porque desde esta versión ocupan aulas.
4. Aplicar:
   ```bash
   dotnet ef database update --project src/GestionReservas.Infrastructure --startup-project src/GestionReservas.Api
   ```

Qué hace con los datos existentes:

- Cada ciclo recibe sus tres períodos **con las fechas del ciclo**, así que nada cambia de comportamiento.
- Cada cursada se asocia según su texto. Un texto desconocido queda como `Anual` y el texto se conserva.
- Las cursadas duplicadas con idéntico texto se unifican, sin perder comisiones.
- Los códigos de comisión existentes no se renombran.

Para volver atrás, usar `database update 20261125160000_AddComisionModalidad`. Eso no vuelve a separar las cursadas unificadas; para recuperar el estado exacto hay que restaurar el backup.

## Pendiente para las etapas siguientes

- **Etapa 2:** cursantes, documentada en [COMISIONES_ETAPA2.md](COMISIONES_ETAPA2.md).
- **Etapa 3:** reubicación con vigencia, documentada en [COMISIONES_ETAPA3.md](COMISIONES_ETAPA3.md).
- Dejar una comisión sin aula a partir de una fecha todavía no está decidido y no se incluye.
