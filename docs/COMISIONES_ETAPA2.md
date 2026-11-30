# Comisiones, etapa 2: cursantes

Contrato para el front. Complementa a [COMISIONES_ETAPA1.md](COMISIONES_ETAPA1.md). Todas las rutas requieren `Authorization: Bearer <token>`.

**A** = Administrador, **S** = Secretaría Académica (`SecretariaAcademica`), **R** = Responsable (`ResponsableEspacio`, solo su departamento).

**Cursantes** son los alumnos que **siguen cursando** a una fecha, no los presentes en una clase. Los inscriptos (`alumnosInscriptos`) se conservan como dato separado.

## Rutas nuevas

| Método y ruta | Roles | Permiso | Éxito |
|---|---|---|---|
| `GET /api/comisiones/{id}/cursantes` | A, S, R | `espacios.ver` | `200` lista |
| `POST /api/comisiones/{id}/cursantes` | A, S, R | `espacios.editar` | `201` registro |

R puede cargar aunque la comisión tenga un aula de otro departamento. No hay rutas para modificar ni borrar registros.

## Cargar

```json
{ "cantidad": 40, "fechaDato": "2026-11-30", "observaciones": "Relevamiento" }
```

| Campo | Regla |
|---|---|
| `cantidad` | Obligatorio. De 0 a los inscriptos de la comisión |
| `fechaDato` | Obligatorio, `yyyy-MM-dd`. No futura (según el día en Buenos Aires) ni anterior a 2000-01-01. Puede ser anterior al inicio del período |
| `observaciones` | Opcional, hasta 300 caracteres. Admite saltos de línea |

Respuesta `201`, a un usuario de Secretaría:

```json
{
  "id": 2, "cantidad": 40, "fechaDato": "2026-11-30", "observaciones": "Relevamiento",
  "fechaCarga": "2026-11-30T03:09:49.0621632Z", "superaInscriptos": false,
  "cargadoPor": { "usuarioId": 2, "nombre": "Secretaría Académica" }
}
```

| Campo | Significado |
|---|---|
| `fechaDato` | Día al que corresponde la cantidad |
| `fechaCarga` | Momento (UTC) en que se cargó |
| `cargadoPor` | Quién lo cargó. **Para R siempre es `null`.** Para A y S es `null` solo en registros anteriores a esta versión |
| `superaInscriptos` | El registro supera a los inscriptos vigentes porque estos se corrigieron después |

## Historial

`GET` devuelve una lista de registros con esa forma, **del más reciente al más antiguo por `fechaDato`**; con la misma fecha, primero el último cargado. Sin cargas devuelve `[]`.

El primero de la lista es normalmente el actual. Para mostrar el valor vigente, usar `cursantesActuales` del listado, que excluye fechas futuras que pudiera haber en datos antiguos.

## Cambios en el listado de comisiones

`GET /api/comisiones` y las respuestas de `POST` y `PUT` de comisión **agregan** dos campos:

```json
{ "cursantesActuales": 40, "fechaCursantes": "2026-11-30" }
```

Sin historial, los dos son `null`. `0` es un valor válido y distinto de `null`.

**Registro actual:** el de `fechaDato` más reciente que no sea futura. Con la misma fecha, el último cargado. Cargar un dato con fecha anterior no cambia el actual.

## Cambios en reglas de la etapa 1

- **Capacidad requerida:** son los cursantes actuales o, si no hay historial, los inscriptos. Se usa al asignar o cambiar de aula, en `capacidadExcedida` y al reducir la capacidad de un espacio.
- **Cargas que exceden el aula:** se guardan igual, y la comisión y la asignación quedan con `capacidadExcedida: true`.
- **Corregir inscriptos:** si se cambian, no pueden quedar por debajo de los cursantes actuales (`409`). Los registros anteriores que superen el nuevo valor se conservan y se marcan con `superaInscriptos`.
- **Eliminar o cambiar materia, ciclo o período:** cualquier registro lo impide, incluso uno de 0.

## Corregir un error de carga

El historial no se modifica. Para corregir:

- **Cantidad mal cargada:** cargar otro registro con **la misma** `fechaDato`; rige el último.
- **Fecha posterior a la correcta:** el registro erróneo sigue siendo el actual hasta que haya otro con esa fecha o una posterior.
- **Inscriptos por debajo de la realidad:** primero corregir los inscriptos y después cargar los cursantes.
- **Inscriptos por encima de la realidad, con cursantes mal cargados:** primero cargar la cantidad correcta y después corregir los inscriptos.

Una comisión con una carga hecha por error **ya no se puede eliminar**.

## Quién y cuándo

- El historial muestra `cargadoPor` y `fechaCarga` a A y S.
- `GET /api/auditoria?accion=CargarCursantes` (permiso `auditoria.ver`) muestra cada carga, con `entidad: "HistorialMatricula"`, el id del registro en `entidadId` y un detalle como "Comisión #3; registro #2: 40 cursantes al 2026-11-30 (inscriptos: 90).".

## Errores

Siempre `ProblemDetails`; mostrar `detail`.

| Código | `detail` de ejemplo |
|---|---|
| `400` | "Los cursantes (91) no pueden superar a los inscriptos (90)." |
| `400` | "La cantidad de cursantes no puede ser negativa. La fecha del dato no puede ser futura." |
| `400` | "Debe indicar la cantidad de cursantes." |
| `403` | "No posee permisos sobre las comisiones de este departamento." |
| `404` | "El recurso 'Comision' con identificador '999999' no fue encontrado." |
| `409` | "No se pueden dejar 35 inscriptos porque hay 40 cursantes actuales." |
| `409` | "No se puede eliminar la comisión porque tiene cursantes cargados." |
| `409` | "La comisión cambió mientras se procesaba el pedido. Volvé a intentar." |

Si una carga y una corrección o eliminación llegan a la vez, se procesan una después de la otra: la segunda se valida contra el resultado de la primera.

## Actualizar la base

Migración: `20261130030439_AdaptHistorialCursantes`. Se aplica después de `AddPeriodosLectivos`; si la etapa 1 todavía no se aplicó, el mismo comando ejecuta las dos.

1. Hacer un backup:
   ```bash
   pg_dump -Fc -h localhost -U postgres -d GestionReservasDb -f antes_etapa2.dump
   ```
2. Ejecutar el control previo, que solo lee datos. Si la etapa 1 está pendiente, correr también su control.
   ```bash
   psql -h localhost -U postgres -d GestionReservasDb -f docs/sql/precheck_etapa2.sql
   ```
   Lo esperable es que no devuelva filas, porque la aplicación nunca escribió en esa tabla. Si aparecen:
   - `BLOQUEA` (cantidad negativa): corregirla antes. La migración se detiene sin cambiar nada.
   - El resto hay que revisarlo. Esos registros decían "alumnos presentes" y pasan a significar "siguen cursando".
   - Una fecha guardada a medianoche UTC queda **un día antes**, porque en Buenos Aires todavía era el día anterior.
3. Aplicar:
   ```bash
   dotnet ef database update --project src/GestionReservas.Infrastructure --startup-project src/GestionReservas.Api
   ```

Cambios en la tabla `HistorialesMatricula`:

| Antes | Después |
|---|---|
| `CantidadAlumnosPresentes` | `CantidadCursantes` (renombrada, mismos valores; no admite negativos) |
| `FechaRegistro` | `FechaCarga` (renombrada, mismos valores; en filas anteriores es aproximada) |
| — | `FechaDato`: el día de Buenos Aires de la antigua `FechaRegistro` |
| Borrado en cascada con la comisión | La base impide borrar una comisión con registros |

Para volver atrás, usar `database update 20261130024915_AddPeriodosLectivos`. Las filas anteriores a la migración vuelven iguales. El esquema anterior tiene una sola fecha: en las cargas hechas con fecha retroactiva se conserva la del dato y se pierde el momento de carga. Para recuperar el estado exacto hay que restaurar el backup.

## Pendiente

**Etapa 3:** reubicación con vigencia, documentada en [COMISIONES_ETAPA3.md](COMISIONES_ETAPA3.md).
