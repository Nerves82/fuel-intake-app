-- Files kept with a case (PDF packets, scans, signed consent forms) once the synced client folders are gone.
-- The bytes live in Azure Blob Storage (private container, Entra sign-in only); this table is the index and
-- the link. BlobName is "{CaseId}/{DocumentId}": no client names in blob storage.
-- Deleting a case keeps its files (soft delete, like the case itself).

CREATE TABLE crm.Document
(
    DocumentId   uniqueidentifier NOT NULL CONSTRAINT PK_Document PRIMARY KEY CONSTRAINT DF_Document_Id DEFAULT NEWSEQUENTIALID(),
    CaseId       uniqueidentifier NOT NULL CONSTRAINT FK_Document_Case REFERENCES crm.ProgramCase (CaseId),
    FileName     nvarchar(260)    NOT NULL,
    BlobName     varchar(200)     NOT NULL,
    ContentType  varchar(100)     NOT NULL,
    SizeBytes    bigint           NOT NULL,
    CreatedAt    datetimeoffset   NOT NULL CONSTRAINT DF_Document_CreatedAt DEFAULT SYSDATETIMEOFFSET(),
    UpdatedAt    datetimeoffset   NOT NULL CONSTRAINT DF_Document_UpdatedAt DEFAULT SYSDATETIMEOFFSET(),
    UpdatedBy    nvarchar(200)    NULL,
    DeletedAt    datetimeoffset   NULL
);
CREATE UNIQUE INDEX UQ_Document_Name ON crm.Document (CaseId, FileName) WHERE DeletedAt IS NULL;
GO
