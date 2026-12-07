case: SELECT "Tag" FROM "EqRow" WHERE ((spo_upper("Note") IS $p0) AND (spo_lower("Title") IS NOT $p1))
trim: SELECT "Tag" FROM "EqRow" WHERE (trim("Note", $p0) IS $p1)
length: SELECT "Tag" FROM "EqRow" WHERE COALESCE(spo_utf16_length("Note") >= $p0, 0)
calendar: SELECT "Tag" FROM "EqRow" WHERE ((CAST(strftime('%Y', ("Moment" / 10000000) - 62135596800, 'unixepoch') AS INTEGER) IS $p0) AND (CAST(strftime('%S', ("Moment" / 10000000) - 62135596800, 'unixepoch') AS INTEGER) IS $p1))
sort: SELECT "Tag" FROM "EqRow" ORDER BY (("Moment" / 864000000000) * 864000000000) ASC NULLS FIRST, spo_utf16_length("Title") DESC NULLS LAST, "Id" ASC NULLS FIRST
