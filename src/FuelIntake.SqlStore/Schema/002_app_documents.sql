-- App-wide lists and settings kept as JSON documents (one row each): Fuel Intake's staff list, vendor list, agency
-- settings and compliance standards. Same JSON as the files in "_Fuel Intake Settings", so the app reads both the same way.
-- No client data belongs here.

CREATE TABLE crm.AppDocument
(
    App        varchar(40)     NOT NULL,
    Name       varchar(100)    NOT NULL,
    Json       nvarchar(max)   NOT NULL CONSTRAINT CK_AppDocument_Json CHECK (ISJSON(Json) = 1),
    UpdatedAt  datetimeoffset  NOT NULL CONSTRAINT DF_AppDocument_UpdatedAt DEFAULT SYSDATETIMEOFFSET(),
    UpdatedBy  nvarchar(200)   NULL,
    CONSTRAINT PK_AppDocument PRIMARY KEY (App, Name)
);
GO
