SELECT "Id" FROM "SfTask" WHERE ((("Code" = ANY(@p0)) OR ("Title" = ANY(@p1))) OR ((("Branch" IS NOT NULL) AND ("Branch" = ANY(@p2))) OR ("Branch" IS NULL))) ORDER BY "Id" ASC
