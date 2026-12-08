filter: SELECT "Tag" FROM "EqRow" WHERE ((replace("Title", @p0, CAST('' AS text))) IS NOT DISTINCT FROM @p1)
projection and sort: SELECT (replace("Title", @p0, CAST('' AS text))) FROM "EqRow" ORDER BY (replace("Title", @p1, CAST('' AS text))) COLLATE "C" ASC NULLS FIRST, "Id" ASC
