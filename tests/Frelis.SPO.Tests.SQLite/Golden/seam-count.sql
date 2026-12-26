SELECT COUNT(*) FROM (SELECT 1 FROM "QfNote" WHERE (("Text" IS $p0) AND (("CreatedBy" IS NOT NULL AND "CreatedBy" = $p1) AND ("Amount" < $p2))))
