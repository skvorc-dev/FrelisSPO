SELECT COUNT(*) FROM (SELECT 1 FROM "QfNote" WHERE (("Id" = ANY(@p0)) AND (("CreatedBy" IS NOT NULL AND "CreatedBy" = @p1) AND ("Amount" < @p2)))) AS t
