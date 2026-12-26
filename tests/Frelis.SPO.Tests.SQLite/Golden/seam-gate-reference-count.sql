SELECT COUNT(*) FROM (SELECT 1 FROM "QfNote" WHERE (("Id" IN ($p0, $p1, $p2, $p3)) AND (("CreatedBy" IS NOT NULL AND "CreatedBy" = $p4) AND ("Amount" < $p5))))
