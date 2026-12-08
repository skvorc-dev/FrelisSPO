arithmetic: SELECT "Tag" FROM "EqRow" WHERE (((("Tag" - $p0) / $p1) IS $p2) AND (("Tag" % $p3) IS $p4))
projection: SELECT spo_upper("Title"), (spo_utf16_length("Title") + $p0), ("Tag" * $p1) FROM "EqRow" WHERE (trim("Note", $p2) IS $p3)
group: SELECT "__k0", COUNT(*) FROM (SELECT CAST(strftime('%Y', ("Moment" / 10000000) - 62135596800, 'unixepoch') AS INTEGER) AS "__k0" FROM "EqRow") GROUP BY "__k0"
