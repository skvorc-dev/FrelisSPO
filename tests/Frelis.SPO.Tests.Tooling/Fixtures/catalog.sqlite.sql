CREATE TABLE sc_parent (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    code VARCHAR(20) NOT NULL UNIQUE,
    score NUMERIC(8,2) DEFAULT 1.5,
    enabled BOOLEAN NOT NULL DEFAULT 1,
    mystery GEOGRAPHY,
    computed TEXT GENERATED ALWAYS AS (upper(code)) STORED
);
CREATE INDEX ix_parent_enabled ON sc_parent (code DESC) /* WHERE false */ WHERE enabled = 1;
CREATE INDEX ix_parent_expression ON sc_parent (lower(code));

CREATE TABLE sc_members (
    area INTEGER NOT NULL,
    code TEXT NOT NULL,
    PRIMARY KEY (area, code)
) WITHOUT ROWID;

CREATE TABLE sc_child (
    id INTEGER PRIMARY KEY,
    area INTEGER NOT NULL,
    code TEXT NOT NULL,
    parent_id INTEGER REFERENCES sc_parent(id),
    FOREIGN KEY (area, code) REFERENCES sc_members ON UPDATE CASCADE ON DELETE RESTRICT
);

CREATE TABLE sc_descending (id INTEGER PRIMARY KEY DESC);
CREATE TABLE sc_unlisted (id INTEGER PRIMARY KEY);
CREATE VIEW sc_active AS SELECT id, code FROM sc_parent WHERE enabled = 1;
