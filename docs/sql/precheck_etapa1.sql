-- Control previo a la migración AddPeriodosLectivos. Solo lee datos: no modifica nada.
-- Se ejecuta sobre la base ANTES de actualizarla:
--   psql -h <host> -p <puerto> -U <usuario> -d <base> -f docs/sql/precheck_etapa1.sql
-- Las secciones marcadas BLOQUEA deben quedar sin filas. Las demás son para revisar.

WITH cursadas AS (
    SELECT "Id", "MateriaId", "CicloLectivoId", "Periodo",
           CASE
               WHEN lower(regexp_replace(btrim("Periodo"), '\s+', ' ', 'g')) IN
                    ('1er cuatrimestre', '1er. cuatrimestre', '1° cuatrimestre', '1º cuatrimestre', '1 cuatrimestre', 'primer cuatrimestre') THEN 1
               WHEN lower(regexp_replace(btrim("Periodo"), '\s+', ' ', 'g')) IN
                    ('2do cuatrimestre', '2do. cuatrimestre', '2° cuatrimestre', '2º cuatrimestre', '2 cuatrimestre', 'segundo cuatrimestre') THEN 2
               ELSE 3
           END AS tipo
      FROM "Cursadas"
),
hallazgos AS (
    SELECT 1 AS orden, 'BLOQUEA: cursadas duplicadas con distinto texto de período' AS control,
           format('materia %s, ciclo %s: cursadas %s (%s)', "MateriaId", "CicloLectivoId",
                  string_agg("Id"::text, ', ' ORDER BY "Id"), string_agg(DISTINCT "Periodo", ' / ')) AS detalle
      FROM cursadas
     GROUP BY "MateriaId", "CicloLectivoId", tipo
    HAVING count(DISTINCT "Periodo") > 1

    UNION ALL
    SELECT 2, 'BLOQUEA: códigos de comisión repetidos',
           format('código %s: comisiones %s', upper(btrim(c."Codigo")), string_agg(c."Id"::text, ', ' ORDER BY c."Id"))
      FROM "Comisiones" c JOIN cursadas cu ON cu."Id" = c."CursadaId"
     GROUP BY cu."MateriaId", cu."CicloLectivoId", cu.tipo, upper(btrim(c."Codigo"))
    HAVING count(*) > 1

    UNION ALL
    SELECT 3, 'BLOQUEA: comisiones con inscriptos negativos', format('comisión %s: %s', "Id", "CantidadInscriptos")
      FROM "Comisiones" WHERE "CantidadInscriptos" < 0

    UNION ALL
    SELECT 4, 'BLOQUEA: ciclos que terminan antes de empezar', format('ciclo %s (%s)', "Id", "Anio")
      FROM "CiclosLectivos"
     WHERE ("FechaFin" AT TIME ZONE 'UTC')::date < ("FechaInicio" AT TIME ZONE 'UTC')::date

    UNION ALL
    SELECT 5, 'Se unifican: cursadas duplicadas idénticas',
           format('materia %s, ciclo %s, "%s": cursadas %s', "MateriaId", "CicloLectivoId", min("Periodo"),
                  string_agg("Id"::text, ', ' ORDER BY "Id"))
      FROM cursadas
     GROUP BY "MateriaId", "CicloLectivoId", tipo
    HAVING count(*) > 1 AND count(DISTINCT "Periodo") = 1

    UNION ALL
    SELECT 6, 'Revisar: texto de período y tipo asignado (3 = Anual)',
           format('"%s" -> %s (%s cursadas)', "Periodo", tipo, count(*))
      FROM cursadas GROUP BY "Periodo", tipo

    UNION ALL
    SELECT 7, 'Revisar: ciclos inactivos no finalizados con asignaciones (pasan a ocupar aulas)',
           format('ciclo %s (%s), hasta %s: %s asignaciones', cl."Id", cl."Anio", (cl."FechaFin" AT TIME ZONE 'UTC')::date, count(*))
      FROM "CiclosLectivos" cl
      JOIN "Cursadas" cu ON cu."CicloLectivoId" = cl."Id"
      JOIN "Comisiones" c ON c."CursadaId" = cu."Id"
      JOIN "AsignacionesEspacio" a ON a."ComisionId" = c."Id"
     WHERE NOT cl."Activo" AND (cl."FechaFin" AT TIME ZONE 'UTC')::date >= (now() AT TIME ZONE 'America/Argentina/Buenos_Aires')::date
     GROUP BY cl."Id", cl."Anio", cl."FechaFin"

    UNION ALL
    SELECT 8, 'Revisar: asignaciones con horario fuera de rango',
           format('asignación %s: %s a %s', "Id", "HoraInicio", "HoraFin")
      FROM "AsignacionesEspacio"
     WHERE "HoraInicio" < interval '0' OR "HoraFin" >= interval '24 hours' OR "HoraFin" <= "HoraInicio"

    UNION ALL
    SELECT 9, 'Revisar: asignaciones en espacios dados de baja o fuera de servicio',
           format('asignación %s en %s', a."Id", e."Codigo")
      FROM "AsignacionesEspacio" a JOIN "Espacios" e ON e."Id" = a."EspacioId"
     WHERE e."FechaBaja" IS NOT NULL OR e."Estado" <> 1
)
SELECT control, detalle FROM hallazgos ORDER BY orden, detalle;
