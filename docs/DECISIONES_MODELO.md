# Decisiones del modelo implementado

Este documento registra diferencias entre el DER conceptual entregado y el modelo relacional del backend para mantener trazable su evolución. No reemplaza la actualización del DER de entrega.

## Responsabilidad de los espacios

El diagrama dibuja una entidad `ResponsableDirecto` vinculada con `Espacio`. El backend vincula cada espacio con `Departamento`; la autorización se aplica a nivel departamental, y un usuario responsable obtiene su alcance mediante `Usuario.DepartamentoId`. Esta decisión coincide con la regla del ENUNCIADO de asignar un departamento responsable, pero no representa un responsable nominal por espacio.

## Vigencia de asignaciones académicas

El diagrama incluye fechas de vigencia y estado en `AsignacionEspacio`. La implementación conserva día y franja recurrente en esa entidad y obtiene las fechas a través de `AsignacionEspacio -> Comision -> Cursada -> PeriodoLectivo`. Además, cada asignación puede tener vigencia propia (`VigenteDesde`, `VigenteHasta`; `null` hereda el borde del período), que se crea al reubicar. El estado del DER (`Actual`, `Programada`, `Anterior`) no se guarda: se calcula según el día.

## Períodos lectivos y ocupación

- `PeriodoLectivo` guarda las fechas (sin hora) del 1er cuatrimestre, el 2do cuatrimestre y el anual de cada ciclo. No figura en el DER. `Cursada` lo referencia con una clave compuesta que obliga a que pertenezca a su ciclo; `Cursada.Periodo` conserva el nombre para el listado.
- Una asignación ocupa su aula en las fechas del período **aunque el ciclo esté en preparación**, para que el resultado no dependa del orden de carga. `CicloLectivo.Activo` solo decide si la cursada se publica en el calendario. La regla está centralizada en `OcupacionAcademica`.
- Los ciclos anteriores a la migración tienen los tres períodos con las fechas del ciclo, que es como se comportaban.
- La unicidad del código de comisión dentro de una cursada usa un índice funcional (`upper(btrim("Codigo"))`) que EF no modela: no hay que eliminarlo al generar migraciones.

## Reubicación y corrección

- Una **corrección** modifica la misma fila y vale para todo su tramo. Una **reubicación** cierra la fila el día anterior y crea otra enlazada con `ReemplazaAsignacionId` (único: la cadena no se bifurca).
- Quitar una reubicación que no empezó la anula y la anterior recupera su vigencia; quitar una iniciada es una corrección y no restaura nada. Se aplica igual desde el `DELETE` y desde la lista del `PUT` de comisión.
- Alta, corrección, baja, reubicación y anulación se arman como un plan y comparten el recorrido de validación y bloqueo (`ComisionesService.Cambios`). Se guarda en tres pasos por el índice único de reemplazo.
- La vigencia efectiva (período recortado por la vigencia propia) se calcula en un solo método del dominio, `AsignacionEspacio.VigenciaEfectiva`.
- Una edición de fechas del ciclo no puede dejar vacío un tramo. Revertir la migración se bloquea si hay vigencias, porque duplicaría la ocupación.

## Historial de cursantes

- `HistorialMatricula` conserva su nombre. `CantidadCursantes` reemplaza a `CantidadAlumnosPresentes` porque mide quiénes siguen cursando, no la asistencia. `FechaDato` (día de la facultad) se separa de `FechaCarga` (instante UTC). Quién cargó cada registro se obtiene de la auditoría.
- El historial solo admite altas y la base impide borrar una comisión que tenga registros.
- El registro actual es el de `FechaDato` más reciente no futura y, con la misma fecha, el de mayor id (las cargas de una comisión están serializadas). La regla está en `CursantesDeComision`.
- Al corregir inscriptos se compara solo con el registro actual: comparar con el máximo histórico impediría para siempre corregir después de una carga errónea.

## Concurrencia académica

Las escrituras bloquean en este orden: ciclo, materia, cursada y comisión (filas, `FOR SHARE` / `FOR UPDATE`) y por último los espacios (`pg_advisory_xact_lock`, en orden de id). Los permisos y las reglas se validan después de bloquear. La carga de cursantes, la corrección de inscriptos y la eliminación comparten el bloqueo de la comisión.

## Roles de usuario

El diagrama representa `rol_id` en Usuario. La implementación usa `UsuarioRol` y `RolPermiso` para permitir varias asignaciones de roles y permisos dinámicos. Es una normalización deliberada que requiere mantener el DER actualizado.

## Auditoría

El ENUNCIADO requiere actor, fecha, acción, entidad afectada, ID y motivo/detalle. La implementación extiende los atributos mínimos del diagrama con entidad, ID y motivo/detalle, y conserva nombre, email y rol del actor en cada evento para que la consulta muestre el contexto histórico aunque el usuario cambie o se elimine. Los eventos previos a estas columnas no tienen esos valores históricos recuperables con certeza.
