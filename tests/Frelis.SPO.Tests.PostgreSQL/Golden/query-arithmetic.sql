arithmetic: SELECT "Tag" FROM "EqRow" WHERE (((("Tag" - @p0) / @p1) IS NOT DISTINCT FROM @p2) AND (("Tag" % @p3) IS NOT DISTINCT FROM @p4))
projection: SELECT (upper("Title" COLLATE "default") COLLATE "C"), ((char_length("Title") + char_length(regexp_replace("Title" COLLATE "C", U&'[^\+010000-\+10FFFF]', '', 'g'))) + @p0), ("Tag" * @p1) FROM "EqRow" WHERE ((btrim("Note", @p2) COLLATE "C") IS NOT DISTINCT FROM @p3)
group: SELECT "__k0", COUNT(*) FROM (SELECT CAST(trunc(EXTRACT(YEAR FROM ("Moment" AT TIME ZONE 'UTC'))) AS integer) AS "__k0" FROM "EqRow") AS t GROUP BY "__k0"
