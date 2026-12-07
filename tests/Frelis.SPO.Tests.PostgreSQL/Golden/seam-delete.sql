DELETE FROM "QfNote" WHERE "Id" = @p0 AND ((("CreatedBy" IS NOT DISTINCT FROM @p1) AND ("Amount" < @p2)))
