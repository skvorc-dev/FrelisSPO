case: SELECT "Tag" FROM "EqRow" WHERE (((upper("Note" COLLATE "default") COLLATE "C") IS NOT DISTINCT FROM @p0) AND ((lower("Title" COLLATE "default") COLLATE "C") IS DISTINCT FROM @p1))
trim: SELECT "Tag" FROM "EqRow" WHERE ((btrim("Note", @p0) COLLATE "C") IS NOT DISTINCT FROM @p1)
length: SELECT "Tag" FROM "EqRow" WHERE COALESCE((char_length("Note") + char_length(regexp_replace("Note" COLLATE "C", U&'[^\+010000-\+10FFFF]', '', 'g'))) >= @p0, FALSE)
calendar: SELECT "Tag" FROM "EqRow" WHERE ((CAST(trunc(EXTRACT(YEAR FROM ("Moment" AT TIME ZONE 'UTC'))) AS integer) IS NOT DISTINCT FROM @p0) AND (CAST(trunc(EXTRACT(SECOND FROM ("Moment" AT TIME ZONE 'UTC'))) AS integer) IS NOT DISTINCT FROM @p1))
sort: SELECT "Tag" FROM "EqRow" ORDER BY (date_trunc('day', "Moment" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') ASC NULLS FIRST, (char_length("Title") + char_length(regexp_replace("Title" COLLATE "C", U&'[^\+010000-\+10FFFF]', '', 'g'))) DESC, "Id" ASC
