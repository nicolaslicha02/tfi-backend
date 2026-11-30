# Comisiones, etapa 3: reubicación con vigencia

Contrato para el front. Complementa a [COMISIONES_ETAPA1.md](COMISIONES_ETAPA1.md) y [COMISIONES_ETAPA2.md](COMISIONES_ETAPA2.md). Todas las rutas requieren `Authorization: Bearer <token>`.

**A** = Administrador, **S** = Secretaría Académica (`SecretariaAcademica`), **R** = Responsable (`ResponsableEspacio`).

## Lo que el front tiene que cambiar

1. **Para mover un aula a partir de una fecha, usar la ruta de reubicación.** El `PUT` sigue funcionando, pero es una **corrección**: reescribe también las fechas pasadas del calendario.
2. **`asignaciones` puede traer a la vez la actual y una programada** para el mismo día y horario. Hay que mostrarlas según `estadoVigencia`.
3. **Las reemplazadas ya vencidas están en `asignacionesAnteriores`**, y no se envían en la lista del `PUT` de comisión.
4. **Antes de borrar, avisar qué va a pasar:** quitar una reubicación que todavía no empezó la anula y devuelve la anterior.

## Corregir o reubicar

| | Corrección | Reubicación |
|---|---|---|
| Para qué | Un dato se cargó mal | Cambia de verdad a partir de una fecha |
| Ruta | `PUT /api/comisiones/{id}/asignaciones/{asignacionId}` | `POST …/{asignacionId}/reubicaciones` |
| Quién | A, S, R | A, S |
| Qué fechas afecta | Todo el tramo de esa fila, también el pasado | Desde `vigenteDesde` hasta el fin del tramo |
| Qué se conserva | Nada del valor anterior en el calendario | La asignación anterior, para las fechas previas |

En ambos casos queda registrado quién y cuándo en el historial de asignaciones.

## Reubicar

`POST /api/comisiones/{id}/asignaciones/{asignacionId}/reubicaciones`

```json
{ "vigenteDesde": "2027-05-17", "espacioId": 5 }
```

| Campo | Regla |
|---|---|
| `vigenteDesde` | Obligatorio, `yyyy-MM-dd` |
| `espacioId` | Obligatorio. No se puede dejar la comisión sin aula con esta ruta |
| `diaSemana`, `horaInicio`, `horaFin` | Opcionales. Si se omiten, se mantienen |

Algo tiene que cambiar: aula, día u horario. Cada horario se reubica por separado; mover dos días son dos pedidos independientes.

Respuesta `201`:

```json
{
  "anterior": {
    "id": 3, "espacioId": 4, "espacioCodigo": "LAB-SIS-01", "espacioNombre": "Laboratorio de Redes y Software",
    "diaSemana": "Monday", "horaInicio": "18:00:00", "horaFin": "21:00:00",
    "capacidadMaxima": 32, "capacidadExcedida": false,
    "vigenteDesde": "2027-03-01", "vigenteHasta": "2027-05-16",
    "estadoVigencia": "Programada", "reemplazaAsignacionId": null
  },
  "nueva": {
    "id": 4, "espacioId": 5, "espacioCodigo": "LAB-SIS-02", "espacioNombre": "Laboratorio de Inteligencia Artificial",
    "diaSemana": "Monday", "horaInicio": "18:00:00", "horaFin": "21:00:00",
    "capacidadMaxima": 30, "capacidadExcedida": false,
    "vigenteDesde": "2027-05-17", "vigenteHasta": "2027-07-09",
    "estadoVigencia": "Programada", "reemplazaAsignacionId": 3
  }
}
```

En este ejemplo las dos figuran como `Programada` porque se consultó antes de que empezara el período.

### Reglas de la fecha

- Hoy o posterior (`400`). "Hoy" es el día en Buenos Aires.
- **Posterior** al inicio de la vigencia de esa asignación (`409`). Para cambiarla entera, se corrige.
- No posterior al fin de su vigencia (`409`).
- El tramo nuevo tiene que incluir al menos una clase (`409`).
- Desde hoy solo vale si **no empezó** la clase de hoy, ni la del horario anterior ni la del nuevo (`409`).

### Otras validaciones

- **Cruces:** se buscan solo desde `vigenteDesde` hasta el fin del tramo.
- **Capacidad:** si cambia el aula, se exige para los cursantes actuales o, sin historial, los inscriptos. Si solo cambia el día o el horario, no se revalida.

### Varias reubicaciones

Se pueden encadenar. Si se reubica desde una fecha anterior a otra reubicación ya cargada, la nueva queda **en el medio**: rige hasta el día anterior a la siguiente, que se mantiene.

## Quitar y anular

`DELETE /api/comisiones/{id}/asignaciones/{asignacionId}` (A, S, R). Lo mismo ocurre al **omitir** una asignación en la lista del `PUT` de comisión.

| Qué se quita | Efecto |
|---|---|
| Una reubicación que **todavía no empezó** | **Se anula:** la anterior recupera su vigencia |
| Una reubicación que ya empezó | Corrección: se borra. La anterior **no** se extiende, y desde esa fecha ese horario queda sin aula |
| Cualquier otra asignación | Se borra la fila completa, también su pasado. Las reubicaciones posteriores se mantienen |

**Todavía no empezó** significa que su `vigenteDesde` es posterior a hoy, o es hoy y no empezó ninguna de las dos clases del día. Se reconoce porque `reemplazaAsignacionId` no es `null` y la fila está `Programada`. El caso de hoy, antes de la clase, ya figura como `Actual`.

Al anular se valida solo lo que se recupera. Responde `409` si en esas fechas:

- el aula anterior tiene otra comisión, una reserva aprobada o un bloqueo;
- el aula anterior está dada de baja o fuera de servicio;
- el horario se superpone con otro de la misma comisión.

No se revalida la capacidad: se vuelve a lo que había y, si no alcanza, queda marcada.

R necesita permiso sobre el aula que quita **y** sobre la que se recupera. Por eso, si ambas son de su departamento, puede anular una reubicación que haya cargado Secretaría.

## Listado de comisiones

Cada asignación agrega:

| Campo | Significado |
|---|---|
| `vigenteDesde`, `vigenteHasta` | Fechas en que rige, ya resueltas. Sin reubicaciones coinciden con las del período |
| `estadoVigencia` | `Programada` (todavía no empezó), `Actual` (incluye hoy) o `Anterior` (ya terminó) |
| `reemplazaAsignacionId` | Id de la asignación a la que reemplazó, o `null` |

La comisión agrega `asignacionesAnteriores`, con la misma forma:

- Ahí van las **reemplazadas que ya vencieron**.
- `asignaciones` tiene el resto: actuales, programadas y las últimas de un período terminado, que figuran `Anterior`.
- `estadoAsignacion` es `Asignada` si `asignaciones` no está vacía.
- `capacidadExcedida` de la comisión considera solo `asignaciones`. En las anteriores siempre es `false`.

`estadoVigencia` se basa en fechas: una asignación está `Actual` aunque hoy no tenga clase.

## Cambios en otras operaciones

- **Calendario, disponibilidad, reservas, bloqueos, conflictos y protección de espacios** respetan la vigencia. El aula anterior queda libre desde el cambio, y la nueva queda ocupada desde esa fecha.
- **Dos horarios de la misma comisión** solo se pisan si además comparten fechas. Una asignación nueva rige todo el período, así que no puede pisar un tramo anterior (`409`).
- **`PUT` de comisión:** la lista incluye solo `asignaciones`. Enviar el id de una anterior da `409`. Las anteriores no se borran al omitirlas.
- **Cambio de ciclo o período:** con reubicaciones da `409`, aun antes del inicio. Cambiar la materia sigue las reglas de la etapa 1.
- **Edición de fechas del ciclo:** da `409` si dejaría una reubicación fuera de su período. Las fechas sin reubicar siguen al período.
- **Eliminar comisión:** mismas reglas; borra también todas sus reubicaciones.

## Historial de asignaciones

`GET /api/comisiones/{id}/historial-asignaciones` (A, S) agrega dos acciones:

| `accion` | Ejemplo de `detalle` |
|---|---|
| `ReubicarEspacioComision` | "Comisión #3; asignación #4 reubica desde 2027-05-17 la asignación #3: antes: aula LAB-SIS-01 (#4), lunes 18:00-21:00; ahora: aula LAB-SIS-02 (#5), lunes 18:00-21:00." |
| `AnularReubicacionComision` | "Comisión #3; asignación #4 anulada la reubicación desde 2027-05-17: se quita aula LAB-SIS-02 (#5), lunes 18:00-21:00; la asignación #3 vuelve a regir hasta 2027-07-09." |

## Errores

Siempre `ProblemDetails`; mostrar `detail`.

| Código | `detail` de ejemplo |
|---|---|
| `400` | "La reubicación no puede regir desde una fecha anterior a hoy." |
| `400` | "Debe indicar el aula de destino." |
| `400` | "La reubicación debe cambiar el aula, el día o el horario." |
| `403` | "Solo Secretaría Académica o Administración puede reubicar aulas desde una fecha." |
| `409` | "La reubicación debe regir después del 2027-05-17, cuando empieza esta asignación. Para cambiarla en toda su vigencia, usá la corrección." |
| `409` | "Esta asignación rige hasta el 2027-05-16; no se puede reubicar desde una fecha posterior." |
| `409` | "La clase de hoy ya empezó. Indicá una fecha desde mañana." |
| `409` | "No hay ninguna clase del lunes entre el 2027-07-07 y el 2027-07-09." |
| `409` | "No se puede anular la reubicación. El espacio tiene una reserva o bloqueo incompatible el 2027-05-24." |
| `409` | "No se puede anular la reubicación porque el aula anterior LAB-SIS-01 está dada de baja." |
| `409` | "La asignación #3 es anterior y no se modifica desde la lista de la comisión. Actualizá los datos y volvé a intentar." |
| `409` | "No se pueden cambiar las fechas porque dejarían una reubicación fuera de su período. Primero anulá o corregí esas asignaciones. Comisiones: K3051." |

## Actualizar la base

Migración: `20261130033821_AddVigenciaAsignaciones`. Si las etapas anteriores no se aplicaron, el mismo comando ejecuta las tres; antes hay que correr sus controles previos.

1. Hacer un backup:
   ```bash
   pg_dump -Fc -h localhost -U postgres -d GestionReservasDb -f antes_etapa3.dump
   ```
2. Aplicar:
   ```bash
   dotnet ef database update --project src/GestionReservas.Infrastructure --startup-project src/GestionReservas.Api
   ```

Esta etapa no necesita control previo: solo agrega las columnas opcionales `VigenteDesde`, `VigenteHasta` y `ReemplazaAsignacionId`. **Las asignaciones existentes quedan con las tres en `null`: rigen todo su período, como antes.**

Para volver atrás, usar `database update 20261130030439_AdaptHistorialCursantes`. **Si ya hay alguna reubicación, la reversión se detiene sin cambiar nada:** sin las columnas, el aula anterior y la nueva ocuparían todo el período a la vez. En ese caso hay que restaurar el backup.

## No incluido

- Dejar un horario sin aula a partir de una fecha mediante una reubicación. Está sin decidir.
- Reubicar varios horarios en un solo pedido.
- Notificaciones, alerta de aula demasiado grande y matriz de permisos.
