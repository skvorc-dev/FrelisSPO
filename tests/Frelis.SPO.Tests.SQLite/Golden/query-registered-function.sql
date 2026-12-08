filter: SELECT "Tag" FROM "EqRow" WHERE ((replace("Title", $p0, '')) IS $p1)
projection and sort: SELECT (replace("Title", $p0, '')) FROM "EqRow" ORDER BY (replace("Title", $p1, '')) ASC NULLS FIRST, "Id" ASC NULLS FIRST
