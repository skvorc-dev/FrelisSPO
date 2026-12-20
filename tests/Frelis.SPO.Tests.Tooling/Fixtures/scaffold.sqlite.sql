CREATE TABLE "class" (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    display_name TEXT NOT NULL
);
CREATE UNIQUE INDEX ux_class_name ON "class" (display_name);

CREATE TABLE sale_order (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    customer_id INTEGER NOT NULL REFERENCES "class"(id),
    item_count INTEGER NOT NULL
);
CREATE INDEX ix_sale_order_customer ON sale_order (customer_id);
