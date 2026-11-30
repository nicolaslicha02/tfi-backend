-- Control previo a la migración AdaptHistorialCursantes. Solo lee datos: no modifica nada.
-- Se ejecuta ANTES de actualizar la base (usa los nombres de columna anteriores):
--   psql -h <host> -p <puerto> -U <usuario> -d <base> -f docs/sql/precheck_etapa2.sql
--
-- La aplicación nunca escribió en HistorialesMatricula: lo esperable es que no devuelva ninguna fila.
-- Si hay filas, registraban "alumnos presentes" y desde ahora se leerán como "siguen cursando".
-- Las secciones marcadas BLOQUEA deben quedar sin filas. Las demás son para revisar.

WITH registros AS (
    SELECT h."Id", h."ComisionId", h."CantidadAlumnosPresentes" AS cantidad, h."FechaRegistro",
           (h."FechaRegistro" AT TIME ZONE 'America/Argentina/Buenos_Aires')::date AS fecha_dato,
           c."CantidadInscriptos" AS inscriptos
      FROM "HistorialesMatricula" h JOIN "Comisiones" c ON c."Id" = h."ComisionId"
),
hallazgos AS (
    SELECT 1 AS orden, 'BLOQUEA: registros con cantidad negativa' AS control,
           format('registro %s (comisión %s): %s', "Id", "ComisionId", cantidad) AS detalle
      FROM registros WHERE cantidad < 0

    UNION ALL
    SELECT 2, 'Revisar: total de registros que pasan a considerarse cursantes',
           format('%s registros en %s comisiones', count(*), count(DISTINCT "ComisionId"))
      FROM registros HAVING count(*) > 0

    UNION ALL
    SELECT 3, 'Revisar: registros que superan a los inscriptos',
           format('registro %s (comisión %s): %s con %s inscriptos', "Id", "ComisionId", cantidad, inscriptos)
      FROM registros WHERE cantidad > inscriptos

    UNION ALL
    SELECT 4, 'Revisar: registros con fecha futura (no cuentan como actuales hasta que llegue)',
           format('registro %s (comisión %s): %s', "Id", "ComisionId", fecha_dato)
      FROM registros WHERE fecha_dato > (now() AT TIME ZONE 'America/Argentina/Buenos_Aires')::date

    UNION ALL
    -- Una fecha guardada sin hora como medianoche UTC corresponde al día anterior en Buenos Aires.
    SELECT 5, 'Revisar: guardados a medianoche UTC; la fecha del dato quedaría un día antes',
           format('registro %s (comisión %s): %s pasa a %s', "Id", "ComisionId",
                  ("FechaRegistro" AT TIME ZONE 'UTC')::date, fecha_dato)
      FROM registros WHERE ("FechaRegistro" AT TIME ZONE 'UTC')::time = time '00:00'
)
SELECT control, detalle FROM hallazgos ORDER BY orden, detalle;
