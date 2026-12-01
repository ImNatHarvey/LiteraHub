namespace LiteraHub.Data.Bootstrap;

internal sealed record Migration(int Version, string Description, string[] Statements);

internal static class Migrations
{
    public static IReadOnlyList<Migration> All { get; } = new[]
    {
        new Migration(1, "Create core tables and indexes", V1()),
        new Migration(2, "Seed roles, statuses, categories, settings", V2()),
        new Migration(3, "Rename Good Condition status to Good", V3()),
        new Migration(4, "Link books to multiple categories", V4()),
        new Migration(5, "Add role permission foundation", V5()),
        new Migration(6, "Add account recovery passkey storage", V6()),
        new Migration(7, "Add staff personal names", V7()),
        new Migration(8, "Recovery limits and audit", V8()),
        new Migration(9, "Protect the original system owner", V9()),
        new Migration(10, "Owner authorization limits and audit", V10()),
        new Migration(11, "Add structured PSGC student addresses", V11()),
        new Migration(12, "Add persistent sign-in attempt limits", V12()),
        new Migration(13, "Add activity audit foundation", V13()),
        new Migration(14, "Student account registration foundation", V14()),
        new Migration(15, "Isolate student permissions and version student sessions", V15()),
        new Migration(16, "Track student record-linked account disablement", V16()),
        new Migration(17, "Enforce loan lifecycle and record return metadata", V17()),
        new Migration(18, "Add transactional book requests and reservations", V18()),
        new Migration(19, "Add renewal requests and FIFO queue indexing", V19()),
        new Migration(20, "Add fine policy snapshots, ledger and student notifications", V20()),
        new Migration(21, "Add deadline-specific circulation reminders", V21()),
        new Migration(22, "Add conservative physical condition classifications", V22()),
        new Migration(23, "Integrate physical copy inventory and condition history", V23()),
        new Migration(24, "Grant library configuration permissions", V24()),
        new Migration(25, "Configure overdue borrowing restriction", V25()),
        new Migration(26, "Separate request and renewal permissions", V26()),
        new Migration(27, "Separate copy and student account permissions", V27()),
        new Migration(28, "Persist staff notification episodes", V28()),
    };

    private static string[] V28() => new[]
    {
        """
        CREATE TABLE dbo.StaffNotifications (
            NotificationId BIGINT IDENTITY PRIMARY KEY,
            UserId INT NOT NULL REFERENCES dbo.Users(UserId) ON DELETE CASCADE,
            Kind NVARCHAR(32) NOT NULL CHECK (Kind IN(N'low-stock',N'overdue',N'due-today',N'pending-requests',N'pending-renewals')),
            EntityId INT NOT NULL CHECK (EntityId>0),
            CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
            ReadAt DATETIME2 NULL,
            ResolvedAt DATETIME2 NULL
        );
        CREATE UNIQUE INDEX UX_StaffNotifications_Active ON dbo.StaffNotifications(UserId,Kind,EntityId) WHERE ResolvedAt IS NULL;
        CREATE INDEX IX_StaffNotifications_History ON dbo.StaffNotifications(UserId,NotificationId DESC) INCLUDE(Kind,EntityId,CreatedAt,ReadAt,ResolvedAt);
        """
    };

    private static string[] V27() => new[]
    {
        """
        INSERT dbo.RolePermissions(RoleId, PermissionKey)
        SELECT r.RoleId, p.NewKey FROM dbo.Roles r
        CROSS JOIN (VALUES
          (N'BooksAdd',N'BooksView',N'BooksAddCopy'),
          (N'BooksEdit',N'BooksView',N'BooksInspectCopy'),
          (N'StudentsManageAccounts',N'StudentsView',N'StudentsProvisionAccounts'),
          (N'StudentsManageAccounts',N'StudentsView',N'StudentsChangeAccountStatus'),
          (N'StudentsManageAccounts',N'StudentsView',N'StudentsRecoverAccounts')
        ) p(OldKey,ViewKey,NewKey)
        WHERE r.Name NOT IN(N'Borrower',N'Student')
          AND EXISTS(SELECT 1 FROM dbo.RolePermissions x WHERE x.RoleId=r.RoleId AND x.PermissionKey=p.OldKey)
          AND EXISTS(SELECT 1 FROM dbo.RolePermissions x WHERE x.RoleId=r.RoleId AND x.PermissionKey=p.ViewKey)
          AND NOT EXISTS(SELECT 1 FROM dbo.RolePermissions x WHERE x.RoleId=r.RoleId AND x.PermissionKey=p.NewKey);
        """
    };

    private static string[] V26() => new[]
    {
        """
        INSERT dbo.RolePermissions(RoleId, PermissionKey)
        SELECT r.RoleId, p.PermissionKey FROM dbo.Roles r
        CROSS JOIN (VALUES(N'BorrowReturnManageRequests'),(N'BorrowReturnReviewRenewals')) p(PermissionKey)
        WHERE r.Name NOT IN(N'Borrower',N'Student')
          AND EXISTS(SELECT 1 FROM dbo.RolePermissions x WHERE x.RoleId=r.RoleId AND x.PermissionKey=N'BorrowReturnBorrow')
          AND EXISTS(SELECT 1 FROM dbo.RolePermissions x WHERE x.RoleId=r.RoleId AND x.PermissionKey=N'BorrowReturnView')
          AND NOT EXISTS(SELECT 1 FROM dbo.RolePermissions x WHERE x.RoleId=r.RoleId AND x.PermissionKey=p.PermissionKey);
        """
    };

    private static string[] V25() => new[]
    {
        """
        IF NOT EXISTS(SELECT 1 FROM dbo.Settings WHERE SettingKey=N'BlockOverdueBorrowing')
            INSERT dbo.Settings(SettingKey,SettingValue) VALUES(N'BlockOverdueBorrowing',N'1');
        """
    };

    private static string[] V24() => new[]
    {
        """
        INSERT dbo.RolePermissions(RoleId, PermissionKey)
        SELECT r.RoleId, p.PermissionKey FROM dbo.Roles r
        CROSS JOIN (VALUES(N'LibraryConfigurationView'),(N'LibraryConfigurationEdit')) p(PermissionKey)
        WHERE r.IsSystem=1 AND r.Name=N'Admin'
          AND NOT EXISTS(SELECT 1 FROM dbo.RolePermissions x WHERE x.RoleId=r.RoleId AND x.PermissionKey=p.PermissionKey);
        """
    };

    private static string Index(string name, string table, string columns) =>
        $"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'{name}' AND object_id = OBJECT_ID(N'dbo.{table}')) " +
        $"CREATE INDEX {name} ON dbo.{table} ({columns});";

    private static string[] V1() => new[]
    {
        """
        IF OBJECT_ID(N'dbo.Roles', N'U') IS NULL
        CREATE TABLE dbo.Roles (
            RoleId   INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Roles PRIMARY KEY,
            Name     NVARCHAR(50) NOT NULL CONSTRAINT UQ_Roles_Name UNIQUE,
            IsActive BIT NOT NULL CONSTRAINT DF_Roles_IsActive DEFAULT 1
        );
        """,
        """
        IF OBJECT_ID(N'dbo.Students', N'U') IS NULL
        CREATE TABLE dbo.Students (
            StudentId    INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Students PRIMARY KEY,
            StudentNo    NVARCHAR(30)  NOT NULL CONSTRAINT UQ_Students_StudentNo UNIQUE,
            FirstName    NVARCHAR(100) NOT NULL,
            MiddleName   NVARCHAR(100) NULL,
            LastName     NVARCHAR(100) NOT NULL,
            HouseNo      NVARCHAR(50)  NOT NULL,
            Street       NVARCHAR(150) NOT NULL,
            Municipality NVARCHAR(100) NOT NULL,
            CityProvince NVARCHAR(100) NOT NULL,
            ZipCode      NVARCHAR(10)  NOT NULL,
            BirthDate    DATE NOT NULL,
            Gender       NVARCHAR(20) NOT NULL,
            MobileNo     NVARCHAR(30) NOT NULL,
            LandlineNo   NVARCHAR(30) NULL,
            Email        NVARCHAR(150) NOT NULL,
            IsActive     BIT NOT NULL CONSTRAINT DF_Students_IsActive DEFAULT 1,
            CreatedAt    DATETIME2(0) NOT NULL CONSTRAINT DF_Students_CreatedAt DEFAULT SYSUTCDATETIME()
        );
        """,
        """
        IF OBJECT_ID(N'dbo.Users', N'U') IS NULL
        CREATE TABLE dbo.Users (
            UserId             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Users PRIMARY KEY,
            Username           NVARCHAR(50) NOT NULL CONSTRAINT UQ_Users_Username UNIQUE,
            PasswordHash       NVARCHAR(100) NOT NULL,
            RoleId             INT NOT NULL CONSTRAINT FK_Users_Roles REFERENCES dbo.Roles(RoleId),
            StudentId          INT NULL CONSTRAINT FK_Users_Students REFERENCES dbo.Students(StudentId),
            MustChangePassword BIT NOT NULL CONSTRAINT DF_Users_MustChange DEFAULT 0,
            IsActive           BIT NOT NULL CONSTRAINT DF_Users_IsActive DEFAULT 1,
            CreatedAt          DATETIME2(0) NOT NULL CONSTRAINT DF_Users_CreatedAt DEFAULT SYSUTCDATETIME()
        );
        """,
        """
        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Users_StudentId' AND object_id = OBJECT_ID(N'dbo.Users'))
        CREATE UNIQUE INDEX UX_Users_StudentId ON dbo.Users (StudentId) WHERE StudentId IS NOT NULL;
        """,
        """
        IF OBJECT_ID(N'dbo.Authors', N'U') IS NULL
        CREATE TABLE dbo.Authors (
            AuthorId   INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Authors PRIMARY KEY,
            FirstName  NVARCHAR(100) NOT NULL,
            MiddleName NVARCHAR(100) NULL,
            LastName   NVARCHAR(100) NOT NULL,
            BirthDate  DATE NULL,
            Gender     NVARCHAR(20) NOT NULL,
            IsActive   BIT NOT NULL CONSTRAINT DF_Authors_IsActive DEFAULT 1,
            CreatedAt  DATETIME2(0) NOT NULL CONSTRAINT DF_Authors_CreatedAt DEFAULT SYSUTCDATETIME()
        );
        """,
        """
        IF OBJECT_ID(N'dbo.Categories', N'U') IS NULL
        CREATE TABLE dbo.Categories (
            CategoryId  INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Categories PRIMARY KEY,
            Name        NVARCHAR(100) NOT NULL CONSTRAINT UQ_Categories_Name UNIQUE,
            Description NVARCHAR(500) NULL,
            IsActive    BIT NOT NULL CONSTRAINT DF_Categories_IsActive DEFAULT 1
        );
        """,
        """
        IF OBJECT_ID(N'dbo.BookStatuses', N'U') IS NULL
        CREATE TABLE dbo.BookStatuses (
            StatusId     INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_BookStatuses PRIMARY KEY,
            Name         NVARCHAR(50) NOT NULL CONSTRAINT UQ_BookStatuses_Name UNIQUE,
            IsBorrowable BIT NOT NULL CONSTRAINT DF_BookStatuses_Borrowable DEFAULT 1,
            IsActive     BIT NOT NULL CONSTRAINT DF_BookStatuses_IsActive DEFAULT 1
        );
        """,
        """
        IF OBJECT_ID(N'dbo.Books', N'U') IS NULL
        CREATE TABLE dbo.Books (
            BookId          INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Books PRIMARY KEY,
            Isbn            VARCHAR(20) NOT NULL CONSTRAINT UQ_Books_Isbn UNIQUE,
            Title           NVARCHAR(300) NOT NULL,
            Description     NVARCHAR(MAX) NULL,
            CategoryId      INT NOT NULL CONSTRAINT FK_Books_Categories REFERENCES dbo.Categories(CategoryId),
            TotalCopies     INT NOT NULL CONSTRAINT DF_Books_Total DEFAULT 1,
            AvailableCopies INT NOT NULL CONSTRAINT DF_Books_Available DEFAULT 1,
            StatusId        INT NOT NULL CONSTRAINT FK_Books_Statuses REFERENCES dbo.BookStatuses(StatusId),
            CoverPath       NVARCHAR(500) NULL,
            IsActive        BIT NOT NULL CONSTRAINT DF_Books_IsActive DEFAULT 1,
            CreatedAt       DATETIME2(0) NOT NULL CONSTRAINT DF_Books_CreatedAt DEFAULT SYSUTCDATETIME(),
            CONSTRAINT CK_Books_Copies CHECK (TotalCopies >= 0 AND AvailableCopies >= 0 AND AvailableCopies <= TotalCopies)
        );
        """,
        """
        IF OBJECT_ID(N'dbo.BookAuthors', N'U') IS NULL
        CREATE TABLE dbo.BookAuthors (
            BookId   INT NOT NULL CONSTRAINT FK_BookAuthors_Books REFERENCES dbo.Books(BookId),
            AuthorId INT NOT NULL CONSTRAINT FK_BookAuthors_Authors REFERENCES dbo.Authors(AuthorId),
            CONSTRAINT PK_BookAuthors PRIMARY KEY (BookId, AuthorId)
        );
        """,
        """
        IF OBJECT_ID(N'dbo.BorrowReturns', N'U') IS NULL
        CREATE TABLE dbo.BorrowReturns (
            BorrowId                INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_BorrowReturns PRIMARY KEY,
            StudentId               INT NOT NULL CONSTRAINT FK_BorrowReturns_Students REFERENCES dbo.Students(StudentId),
            BookId                  INT NOT NULL CONSTRAINT FK_BorrowReturns_Books REFERENCES dbo.Books(BookId),
            Isbn                    VARCHAR(20) NOT NULL,
            BorrowDate              DATE NOT NULL,
            DueDate                 DATE NOT NULL,
            ReturnDate              DATE NULL,
            Remarks                 NVARCHAR(500) NULL,
            Status                  NVARCHAR(20) NOT NULL CONSTRAINT DF_BorrowReturns_Status DEFAULT N'Borrowed'
                                    CONSTRAINT CK_BorrowReturns_Status CHECK (Status IN (N'Borrowed', N'Returned')),
            ReturnConditionStatusId INT NULL CONSTRAINT FK_BorrowReturns_Condition REFERENCES dbo.BookStatuses(StatusId),
            CreatedByUserId         INT NULL CONSTRAINT FK_BorrowReturns_Users REFERENCES dbo.Users(UserId),
            CreatedAt               DATETIME2(0) NOT NULL CONSTRAINT DF_BorrowReturns_CreatedAt DEFAULT SYSUTCDATETIME()
        );
        """,
        """
        IF OBJECT_ID(N'dbo.Settings', N'U') IS NULL
        CREATE TABLE dbo.Settings (
            SettingKey   NVARCHAR(50)  NOT NULL CONSTRAINT PK_Settings PRIMARY KEY,
            SettingValue NVARCHAR(200) NOT NULL
        );
        """,
        Index("IX_Books_Title", "Books", "Title"),
        Index("IX_Books_CategoryId", "Books", "CategoryId"),
        Index("IX_Books_StatusId", "Books", "StatusId"),
        Index("IX_BookAuthors_AuthorId", "BookAuthors", "AuthorId"),
        Index("IX_Authors_Name", "Authors", "LastName, FirstName"),
        Index("IX_Students_Name", "Students", "LastName, FirstName"),
        Index("IX_BorrowReturns_BorrowDate", "BorrowReturns", "BorrowDate"),
        Index("IX_BorrowReturns_DueDate", "BorrowReturns", "DueDate"),
        Index("IX_BorrowReturns_ReturnDate", "BorrowReturns", "ReturnDate"),
        Index("IX_BorrowReturns_StudentId", "BorrowReturns", "StudentId"),
        Index("IX_BorrowReturns_BookId", "BorrowReturns", "BookId"),
        Index("IX_BorrowReturns_Isbn", "BorrowReturns", "Isbn"),
    };

    private static string[] V2() => new[]
    {
        """
        INSERT INTO dbo.Roles (Name)
        SELECT v.Name FROM (VALUES (N'Admin'), (N'Librarian'), (N'Borrower')) AS v(Name)
        WHERE NOT EXISTS (SELECT 1 FROM dbo.Roles r WHERE r.Name = v.Name);
        """,
        """
        INSERT INTO dbo.BookStatuses (Name, IsBorrowable)
        SELECT v.Name, v.IsBorrowable FROM (VALUES (N'Good', 1), (N'Damaged', 0)) AS v(Name, IsBorrowable)
        WHERE NOT EXISTS (SELECT 1 FROM dbo.BookStatuses s WHERE s.Name = v.Name);
        """,
        """
        INSERT INTO dbo.Categories (Name, Description)
        SELECT v.Name, v.Description FROM (VALUES
            (N'Fiction', N'Novels and short stories'),
            (N'Non-Fiction', N'Factual and informational books'),
            (N'Science', N'Natural and applied sciences'),
            (N'Technology', N'Computing, engineering and IT'),
            (N'Mathematics', N'Mathematics and statistics'),
            (N'History', N'History and social studies'),
            (N'Literature', N'Poetry, drama and literary works'),
            (N'Reference', N'Dictionaries, encyclopedias and handbooks')
        ) AS v(Name, Description)
        WHERE NOT EXISTS (SELECT 1 FROM dbo.Categories c WHERE c.Name = v.Name);
        """,
        """
        INSERT INTO dbo.Settings (SettingKey, SettingValue)
        SELECT v.SettingKey, v.SettingValue FROM (VALUES (N'LoanDays', N'7'), (N'MaxActiveLoans', N'3')) AS v(SettingKey, SettingValue)
        WHERE NOT EXISTS (SELECT 1 FROM dbo.Settings s WHERE s.SettingKey = v.SettingKey);
        """,
    };
    private static string[] V3() => new[]
    {
        """
        -- Preserve the existing StatusId so every book keeps its condition.
        -- If a separate Good status already exists, merge references first.
        DECLARE @oldId INT = (
            SELECT TOP (1) StatusId FROM dbo.BookStatuses
            WHERE Name = N'Good Condition' ORDER BY StatusId);
        DECLARE @goodId INT = (
            SELECT TOP (1) StatusId FROM dbo.BookStatuses
            WHERE Name = N'Good' ORDER BY StatusId);

        IF @oldId IS NOT NULL
        BEGIN
            IF @goodId IS NOT NULL
            BEGIN
                UPDATE dbo.Books SET StatusId = @goodId
                WHERE StatusId = @oldId;
                DELETE FROM dbo.BookStatuses WHERE StatusId = @oldId;
            END
            ELSE
            BEGIN
                UPDATE dbo.BookStatuses SET Name = N'Good', IsBorrowable = 1
                WHERE StatusId = @oldId;
            END
        END;
        """,
    };
    // V4 is additive and transactionally applied by DatabaseBootstrapper.
    // Keep Books.CategoryId as the primary category for older queries/clients.
    private static string[] V4() => new[]
    {
        """
        IF OBJECT_ID(N'dbo.BookCategories', N'U') IS NULL
        BEGIN
            CREATE TABLE dbo.BookCategories (
                BookId INT NOT NULL
                    CONSTRAINT FK_BookCategories_Books
                    REFERENCES dbo.Books(BookId),
                CategoryId INT NOT NULL
                    CONSTRAINT FK_BookCategories_Categories
                    REFERENCES dbo.Categories(CategoryId),
                CONSTRAINT PK_BookCategories PRIMARY KEY (BookId, CategoryId)
            );
        END;
        """,
        """
        IF NOT EXISTS (
            SELECT 1 FROM sys.indexes
            WHERE name = N'IX_BookCategories_CategoryId'
              AND object_id = OBJECT_ID(N'dbo.BookCategories')
        )
            CREATE INDEX IX_BookCategories_CategoryId
            ON dbo.BookCategories (CategoryId, BookId);
        """,
        """
        -- Backfill existing books and repair missing primary links on rerun.
        INSERT INTO dbo.BookCategories (BookId, CategoryId)
        SELECT b.BookId, b.CategoryId
        FROM dbo.Books b
        WHERE NOT EXISTS (
            SELECT 1 FROM dbo.BookCategories bc
            WHERE bc.BookId = b.BookId AND bc.CategoryId = b.CategoryId
        );
        """
    };

    // V5 is additive. Authorization remains on the existing matrix until the enforcement batch.
    private static string[] V5() => new[]
    {
        """
        IF COL_LENGTH(N'dbo.Roles', N'Description') IS NULL
            ALTER TABLE dbo.Roles ADD Description NVARCHAR(500) NULL;
        IF COL_LENGTH(N'dbo.Roles', N'IsSystem') IS NULL
            ALTER TABLE dbo.Roles ADD IsSystem BIT NOT NULL
                CONSTRAINT DF_Roles_IsSystem DEFAULT 0;
        """,
        """
        UPDATE dbo.Roles SET IsSystem = 1
        WHERE Name IN (N'Admin', N'Librarian', N'Borrower');
        """,
        """
        IF OBJECT_ID(N'dbo.RolePermissions', N'U') IS NULL
        CREATE TABLE dbo.RolePermissions (
            RoleId INT NOT NULL CONSTRAINT FK_RolePermissions_Roles
                REFERENCES dbo.Roles(RoleId),
            PermissionKey NVARCHAR(64) NOT NULL,
            CONSTRAINT PK_RolePermissions PRIMARY KEY (RoleId, PermissionKey)
        );
        """,
        """
        INSERT INTO dbo.RolePermissions (RoleId, PermissionKey)
        SELECT r.RoleId, p.PermissionKey
        FROM dbo.Roles r CROSS JOIN (VALUES
            (N'ViewCatalog'),
            (N'ManageBooks'),
            (N'ManageStudents'),
            (N'CreateLookups'),
            (N'ManageLookups'),
            (N'ProcessBorrowReturn'),
            (N'ViewReports'),
            (N'ManageUsers'),
            (N'HardDelete'),
            (N'ViewOwnLoans'),
            (N'BooksView'),
            (N'BooksAdd'),
            (N'BooksEdit'),
            (N'BooksArchiveRestore'),
            (N'BooksDelete'),
            (N'AuthorsView'),
            (N'AuthorsAdd'),
            (N'AuthorsEdit'),
            (N'AuthorsArchiveRestore'),
            (N'AuthorsDelete'),
            (N'CategoriesView'),
            (N'CategoriesAdd'),
            (N'CategoriesEdit'),
            (N'CategoriesArchiveRestore'),
            (N'CategoriesDelete'),
            (N'StudentsView'),
            (N'StudentsAdd'),
            (N'StudentsEdit'),
            (N'StudentsArchiveRestore'),
            (N'StudentsDelete'),
            (N'UsersView'),
            (N'UsersAdd'),
            (N'UsersEdit'),
            (N'UsersArchiveRestore'),
            (N'UsersDelete'),
            (N'RolesView'),
            (N'RolesAdd'),
            (N'RolesEdit'),
            (N'RolesArchiveRestore'),
            (N'RolesDelete'),
            (N'BorrowReturnView'),
            (N'BorrowReturnBorrow'),
            (N'BorrowReturnReturn'),
            (N'ReportsView'),
            (N'ReportsExport'),
            (N'ActivityLogView')
        ) p(PermissionKey)
        WHERE r.Name = N'Admin' AND NOT EXISTS (
            SELECT 1 FROM dbo.RolePermissions rp
            WHERE rp.RoleId = r.RoleId AND rp.PermissionKey = p.PermissionKey);
        """,
        """
        INSERT INTO dbo.RolePermissions (RoleId, PermissionKey)
        SELECT r.RoleId, p.PermissionKey
        FROM dbo.Roles r CROSS JOIN (VALUES
            (N'ViewCatalog'),
            (N'ManageBooks'),
            (N'ManageStudents'),
            (N'CreateLookups'),
            (N'ProcessBorrowReturn'),
            (N'ViewReports'),
            (N'BooksView'),
            (N'BooksAdd'),
            (N'BooksEdit'),
            (N'BooksArchiveRestore'),
            (N'StudentsView'),
            (N'StudentsAdd'),
            (N'StudentsEdit'),
            (N'StudentsArchiveRestore'),
            (N'AuthorsView'),
            (N'AuthorsAdd'),
            (N'CategoriesView'),
            (N'CategoriesAdd'),
            (N'BorrowReturnView'),
            (N'BorrowReturnBorrow'),
            (N'BorrowReturnReturn'),
            (N'ReportsView')
        ) p(PermissionKey)
        WHERE r.Name = N'Librarian' AND NOT EXISTS (
            SELECT 1 FROM dbo.RolePermissions rp
            WHERE rp.RoleId = r.RoleId AND rp.PermissionKey = p.PermissionKey);
        """,
        """
        INSERT INTO dbo.RolePermissions (RoleId, PermissionKey)
        SELECT r.RoleId, p.PermissionKey
        FROM dbo.Roles r CROSS JOIN (VALUES
            (N'ViewCatalog'),
            (N'ViewOwnLoans'),
            (N'BooksView'),
            (N'AuthorsView'),
            (N'CategoriesView')
        ) p(PermissionKey)
        WHERE r.Name = N'Borrower' AND NOT EXISTS (
            SELECT 1 FROM dbo.RolePermissions rp
            WHERE rp.RoleId = r.RoleId AND rp.PermissionKey = p.PermissionKey);
        """,
    };
    private static string[] V6() => new[]
    {
        """
        IF COL_LENGTH(N'dbo.Users', N'RecoveryPasskeyHash') IS NULL
            ALTER TABLE dbo.Users ADD RecoveryPasskeyHash NVARCHAR(100) NULL;
        IF COL_LENGTH(N'dbo.Users', N'RecoveryPasskeyCreatedAt') IS NULL
            ALTER TABLE dbo.Users ADD RecoveryPasskeyCreatedAt DATETIME2(0) NULL;
        """,
    };
    private static string[] V7() => new[]
    {
        """
        IF COL_LENGTH(N'dbo.Users', N'FirstName') IS NULL ALTER TABLE dbo.Users ADD FirstName NVARCHAR(100) NULL;
        IF COL_LENGTH(N'dbo.Users', N'MiddleName') IS NULL ALTER TABLE dbo.Users ADD MiddleName NVARCHAR(100) NULL;
        IF COL_LENGTH(N'dbo.Users', N'LastName') IS NULL ALTER TABLE dbo.Users ADD LastName NVARCHAR(100) NULL;
        """
    };
    private static string[] V8() => new[]
    {
        """
        ALTER TABLE dbo.Users ADD RecoveryFailures INT NOT NULL DEFAULT 0, RecoveryLockedUntil DATETIME2 NULL;
        CREATE TABLE dbo.RecoveryAudit (
            AuditId BIGINT IDENTITY PRIMARY KEY, UserId INT NULL, ActorUserId INT NULL,
            EventType NVARCHAR(40) NOT NULL, CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
        );
        """
    };
    private static string[] V9() => new[]
    {
        """
        ALTER TABLE dbo.Users ADD IsSystemOwner BIT NOT NULL
            CONSTRAINT DF_Users_IsSystemOwner DEFAULT 0;
        """,
        """
        IF EXISTS (SELECT 1 FROM dbo.Users)
        BEGIN
            IF NOT EXISTS (SELECT 1 FROM dbo.Users u JOIN dbo.Roles r ON r.RoleId=u.RoleId
                WHERE u.UserId=1 AND u.IsActive=1 AND r.Name=N'Admin' AND r.IsActive=1 AND r.IsSystem=1)
                THROW 51001, 'Original bootstrap account is missing or not an active Admin. Restore a verified backup before upgrading.', 1;
            UPDATE dbo.Users SET IsSystemOwner=1 WHERE UserId=1;
        END;
        CREATE UNIQUE INDEX UX_Users_OneSystemOwner ON dbo.Users(IsSystemOwner) WHERE IsSystemOwner=1;
        ALTER TABLE dbo.Users ADD CONSTRAINT UQ_Users_OwnerIdentity UNIQUE (UserId, IsSystemOwner, RoleId, IsActive);
        CREATE TABLE dbo.SystemOwnerAnchor (
            SingletonId INT NOT NULL CONSTRAINT PK_SystemOwnerAnchor PRIMARY KEY CHECK (SingletonId=1),
            UserId INT NOT NULL,
            IsSystemOwner BIT NOT NULL CHECK (IsSystemOwner=1),
            RoleId INT NOT NULL,
            IsActive BIT NOT NULL CHECK (IsActive=1),
            CONSTRAINT FK_SystemOwnerAnchor_Users FOREIGN KEY (UserId,IsSystemOwner,RoleId,IsActive)
                REFERENCES dbo.Users(UserId,IsSystemOwner,RoleId,IsActive)
        );
        INSERT dbo.SystemOwnerAnchor(SingletonId,UserId,IsSystemOwner,RoleId,IsActive)
        SELECT 1,UserId,IsSystemOwner,RoleId,IsActive FROM dbo.Users WHERE IsSystemOwner=1;
        """,
        """
        CREATE TRIGGER dbo.TR_SystemOwnerAnchor_Immutable ON dbo.SystemOwnerAnchor
        AFTER UPDATE, DELETE AS
        BEGIN
            SET NOCOUNT ON;
            IF EXISTS (SELECT 1 FROM deleted)
                THROW 51002, 'The system owner anchor cannot be modified or removed.', 1;
        END;
        """
    };
    private static string[] V10() => new[]
    {
        """
        CREATE TABLE dbo.OwnerAuthorizationState (
            SingletonId INT NOT NULL PRIMARY KEY CHECK (SingletonId=1),
            Failures INT NOT NULL DEFAULT 0 CHECK (Failures>=0),
            LockedUntil DATETIME2 NULL
        );
        INSERT dbo.OwnerAuthorizationState(SingletonId) VALUES(1);
        CREATE TABLE dbo.OwnerAuthorizationAudit (
            AuditId BIGINT IDENTITY PRIMARY KEY,
            ActorUserId INT NOT NULL, TargetUserId INT NOT NULL,
            OwnerUserId INT NOT NULL, RequestedAction NVARCHAR(50) NOT NULL,
            Outcome NVARCHAR(30) NOT NULL,
            CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
        );
        """
    };
    private static string[] V11() => new[]
    {
        """
        ALTER TABLE dbo.Students ADD
            RegionCode VARCHAR(10) NULL, ProvinceCode VARCHAR(10) NULL,
            CityMunicipalityCode VARCHAR(10) NULL, BarangayCode VARCHAR(10) NULL,
            RegionName NVARCHAR(100) NULL, BarangayName NVARCHAR(100) NULL;
        """,
        """
        ALTER TABLE dbo.Students ADD CONSTRAINT CK_Students_PsgcAddress CHECK (
            (RegionCode IS NULL AND ProvinceCode IS NULL AND CityMunicipalityCode IS NULL AND BarangayCode IS NULL AND RegionName IS NULL AND BarangayName IS NULL)
            OR (RegionCode IS NOT NULL AND CityMunicipalityCode IS NOT NULL AND BarangayCode IS NOT NULL AND RegionName IS NOT NULL AND BarangayName IS NOT NULL
                AND LEN(RegionCode) = 10 AND LEN(CityMunicipalityCode) = 10 AND LEN(BarangayCode) = 10
                AND RegionCode NOT LIKE '%[^0-9]%' AND CityMunicipalityCode NOT LIKE '%[^0-9]%' AND BarangayCode NOT LIKE '%[^0-9]%'
                AND (ProvinceCode IS NULL OR (LEN(ProvinceCode) = 10 AND ProvinceCode NOT LIKE '%[^0-9]%'))));
        """
    };
    private static string[] V12() => new[]
    {
        """
        ALTER TABLE dbo.Users ADD
            LoginFailures INT NOT NULL CONSTRAINT DF_Users_LoginFailures DEFAULT 0,
            LoginLockedUntil DATETIME2 NULL;
        """,
        """
        ALTER TABLE dbo.Users ADD CONSTRAINT CK_Users_LoginAttempts CHECK (
            (LoginFailures BETWEEN 0 AND 4 AND LoginLockedUntil IS NULL)
            OR (LoginFailures = 5 AND LoginLockedUntil IS NOT NULL));
        """
    };
    private static string[] V13() => new[]
    {
        """
        CREATE TABLE dbo.ActivityAudit (
            AuditId BIGINT IDENTITY PRIMARY KEY,
            ActorUserId INT NULL,
            ActorUsername NVARCHAR(50) NULL,
            ActorRole NVARCHAR(50) NULL,
            Module NVARCHAR(40) NOT NULL,
            Action NVARCHAR(40) NOT NULL,
            EntityId INT NULL,
            Outcome NVARCHAR(20) NOT NULL CHECK (Outcome IN (N'Success',N'Failed',N'Denied')),
            Description NVARCHAR(160) NOT NULL,
            CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
        );
        CREATE INDEX IX_ActivityAudit_CreatedAt ON dbo.ActivityAudit(CreatedAt DESC, AuditId DESC);
        CREATE INDEX IX_ActivityAudit_Module ON dbo.ActivityAudit(Module, CreatedAt DESC);
        """
    };
    private static string[] V14() => new[]
    {
        """
        IF EXISTS (SELECT 1 FROM dbo.Roles WHERE Name=N'Student')
            THROW 51014, 'A custom Student role conflicts with the reserved display name. Rename it before upgrading.', 1;
        INSERT dbo.RolePermissions(RoleId, PermissionKey)
        SELECT RoleId, N'StudentsManageAccounts' FROM dbo.Roles r
        WHERE r.Name IN (N'Admin', N'Librarian') AND r.IsSystem=1
          AND NOT EXISTS (SELECT 1 FROM dbo.RolePermissions p WHERE p.RoleId=r.RoleId AND p.PermissionKey=N'StudentsManageAccounts');
        """,
        """
        CREATE TABLE dbo.StudentRegistrations (
            RegistrationId INT IDENTITY PRIMARY KEY,
            StudentId INT NULL REFERENCES dbo.Students(StudentId) ON DELETE SET NULL,
            Status VARCHAR(12) NOT NULL DEFAULT 'Pending',
            SubmittedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
            ExpiresAt DATETIME2 NOT NULL,
            ReviewedAt DATETIME2 NULL,
            ReviewerUserId INT NULL,
            AccountUserId INT NULL,
            DecisionCode VARCHAR(32) NULL,
            CONSTRAINT CK_StudentRegistrations_Dates CHECK (ExpiresAt > SubmittedAt),
            CONSTRAINT CK_StudentRegistrations_State CHECK (
                (Status='Pending' AND ReviewedAt IS NULL AND ReviewerUserId IS NULL AND AccountUserId IS NULL AND DecisionCode IS NULL)
                OR (Status='Approved' AND ReviewedAt IS NOT NULL AND ReviewerUserId IS NOT NULL AND AccountUserId IS NOT NULL AND DecisionCode IS NOT NULL AND DecisionCode='IdentityVerified')
                OR (Status='Rejected' AND ReviewedAt IS NOT NULL AND ReviewerUserId IS NOT NULL AND AccountUserId IS NULL AND DecisionCode IS NOT NULL AND DecisionCode IN ('IdentityNotVerified','NotEligible'))
                OR (Status='Expired' AND ReviewedAt IS NOT NULL AND ReviewerUserId IS NULL AND AccountUserId IS NULL AND DecisionCode IS NOT NULL AND DecisionCode='Expired'))
        );
        CREATE UNIQUE INDEX UX_StudentRegistrations_Pending ON dbo.StudentRegistrations(StudentId)
            WHERE Status='Pending' AND StudentId IS NOT NULL;
        CREATE INDEX IX_StudentRegistrations_Queue ON dbo.StudentRegistrations(Status, ExpiresAt, RegistrationId);
        CREATE TABLE dbo.StudentRegistrationThrottle (
            SingletonId INT PRIMARY KEY CHECK (SingletonId=1),
            WindowStartedAt DATETIME2 NOT NULL,
            Attempts INT NOT NULL CHECK (Attempts BETWEEN 0 AND 10)
        );
        INSERT dbo.StudentRegistrationThrottle VALUES(1,SYSUTCDATETIME(),0);
        """
    };
    private static string[] V15() => new[]
    {
        """
        ALTER TABLE dbo.Users ADD SessionVersion BIGINT NOT NULL CONSTRAINT DF_Users_SessionVersion DEFAULT 0;
        """,
        """
        ALTER TABLE dbo.Users ADD CONSTRAINT CK_Users_SessionVersion CHECK (SessionVersion>=0);
        """,
        """
        DELETE p FROM dbo.RolePermissions p JOIN dbo.Roles r ON r.RoleId=p.RoleId
        WHERE r.Name=N'Borrower' AND r.IsSystem=1;
        """
    };
    private static string[] V16() => new[]
    {
        """
        ALTER TABLE dbo.Users ADD DisabledByStudentArchive BIT NOT NULL
            CONSTRAINT DF_Users_DisabledByStudentArchive DEFAULT 0;
        """,
        """
        ALTER TABLE dbo.Users ADD CONSTRAINT CK_Users_DisabledByStudentArchive CHECK (
            DisabledByStudentArchive=0 OR (StudentId IS NOT NULL AND IsActive=0 AND IsSystemOwner=0));
        """
    };
    private static string[] V17() => new[]
    {
        """
        -- Fail without modifying legacy data if historical rows violate the new invariants.
        ALTER TABLE dbo.BorrowReturns WITH CHECK ADD CONSTRAINT CK_BorrowReturns_Lifecycle CHECK (
            DueDate >= BorrowDate AND
            ((Status=N'Borrowed' AND ReturnDate IS NULL AND ReturnConditionStatusId IS NULL)
             OR (Status=N'Returned' AND ReturnDate IS NOT NULL AND ReturnDate >= BorrowDate)));
        CREATE UNIQUE INDEX UX_BorrowReturns_ActiveStudentBook ON dbo.BorrowReturns(StudentId, BookId)
            WHERE Status=N'Borrowed' AND ReturnDate IS NULL;
        CREATE INDEX IX_BorrowReturns_ActiveBook ON dbo.BorrowReturns(BookId, StudentId)
            WHERE Status=N'Borrowed' AND ReturnDate IS NULL;
        IF EXISTS (
            SELECT 1 FROM dbo.Books b WHERE CAST(b.AvailableCopies AS BIGINT) +
            (SELECT COUNT_BIG(*) FROM dbo.BorrowReturns l WHERE l.BookId=b.BookId AND l.Status=N'Borrowed') > b.TotalCopies)
            THROW 51017, 'Existing inventory conflicts with active loans. Review inventory before upgrading.', 1;
        """,
        """
        ALTER TABLE dbo.BorrowReturns ADD ReturnRemarks NVARCHAR(500) NULL,
            ReturnedByUserId INT NULL, ReturnedAt DATETIME2 NULL;
        """,
        """
        -- Store actor identifier as historical metadata, without blocking future staff deletion.
        -- Existing returned loans retain NULL for unknown historical metadata.
        ALTER TABLE dbo.BorrowReturns WITH CHECK ADD CONSTRAINT CK_BorrowReturns_ReturnMetadata CHECK (
            Status=N'Returned' OR (ReturnRemarks IS NULL AND ReturnedByUserId IS NULL AND ReturnedAt IS NULL));
        """
    };
    private static string[] V18() => new[]
    {
        """
        CREATE TABLE dbo.BookRequests (
            RequestId INT IDENTITY PRIMARY KEY,
            StudentId INT NOT NULL REFERENCES dbo.Students(StudentId),
            BookId INT NOT NULL REFERENCES dbo.Books(BookId),
            Status NVARCHAR(20) NOT NULL DEFAULT N'Pending',
            SubmittedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
            PendingUntil DATETIME2 NOT NULL,
            PickupUntil DATETIME2 NULL,
            ReviewedAt DATETIME2 NULL,
            ReviewerUserId INT NULL,
            ClosedAt DATETIME2 NULL,
            BorrowId INT NULL REFERENCES dbo.BorrowReturns(BorrowId),
            CONSTRAINT CK_BookRequests_State CHECK (
                PendingUntil>SubmittedAt AND
                ((Status=N'Pending' AND PickupUntil IS NULL AND ReviewedAt IS NULL AND ReviewerUserId IS NULL AND ClosedAt IS NULL AND BorrowId IS NULL)
                 OR (Status=N'Ready' AND PickupUntil IS NOT NULL AND ReviewedAt IS NOT NULL AND ReviewerUserId IS NOT NULL AND ClosedAt IS NULL AND BorrowId IS NULL)
                 OR (Status=N'PickedUp' AND PickupUntil IS NOT NULL AND ReviewedAt IS NOT NULL AND ReviewerUserId IS NOT NULL AND ClosedAt IS NOT NULL AND BorrowId IS NOT NULL)
                 OR (Status IN(N'Rejected',N'Cancelled',N'Expired') AND ClosedAt IS NOT NULL AND BorrowId IS NULL)))
        );
        CREATE UNIQUE INDEX UX_BookRequests_Open ON dbo.BookRequests(StudentId,BookId)
            WHERE Status IN(N'Pending',N'Ready');
        CREATE UNIQUE INDEX UX_BookRequests_Borrow ON dbo.BookRequests(BorrowId) WHERE BorrowId IS NOT NULL;
        CREATE INDEX IX_BookRequests_Book ON dbo.BookRequests(BookId,Status);
        CREATE INDEX IX_BookRequests_Expiry ON dbo.BookRequests(Status,PendingUntil,PickupUntil);
        INSERT dbo.Settings(SettingKey,SettingValue)
        SELECT v.k,v.val FROM (VALUES(N'RequestPendingDays',N'7'),(N'ReservationPickupHours',N'48')) v(k,val)
        WHERE NOT EXISTS(SELECT 1 FROM dbo.Settings s WHERE s.SettingKey=v.k);
        """,
        """
        CREATE TRIGGER dbo.TR_Books_ReservationInventory ON dbo.Books AFTER UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF EXISTS (SELECT 1 FROM inserted b WHERE CAST(b.AvailableCopies AS BIGINT)
                +(SELECT COUNT_BIG(*) FROM dbo.BorrowReturns l WHERE l.BookId=b.BookId AND l.Status=N'Borrowed')
                +(SELECT COUNT_BIG(*) FROM dbo.BookRequests r WHERE r.BookId=b.BookId AND r.Status=N'Ready') > b.TotalCopies)
                THROW 51018, 'Inventory conflicts with active loans or reservations.', 1;
            IF EXISTS (SELECT 1 FROM inserted b JOIN dbo.BookStatuses s ON s.StatusId=b.StatusId
                WHERE (b.IsActive=0 OR s.IsActive=0 OR s.IsBorrowable=0)
                AND EXISTS(SELECT 1 FROM dbo.BookRequests r WHERE r.BookId=b.BookId AND r.Status=N'Ready'))
                THROW 51019, 'Release active reservations before archiving or changing book condition.', 1;
        END;
        """
    };
    private static string[] V19() => new[]
    {
        """
        CREATE TABLE dbo.LoanRenewals (
            RenewalId INT IDENTITY PRIMARY KEY,
            BorrowId INT NOT NULL REFERENCES dbo.BorrowReturns(BorrowId),
            Status NVARCHAR(12) NOT NULL DEFAULT N'Pending',
            OriginalDueDate DATE NOT NULL,
            ExtensionDays INT NOT NULL CHECK (ExtensionDays BETWEEN 1 AND 365),
            NewDueDate DATE NULL,
            SubmittedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
            ReviewedAt DATETIME2 NULL,
            ReviewerUserId INT NULL,
            CONSTRAINT CK_LoanRenewals_State CHECK (
                (Status=N'Pending' AND ReviewedAt IS NULL AND ReviewerUserId IS NULL AND NewDueDate IS NULL)
                OR (Status=N'Approved' AND ReviewedAt IS NOT NULL AND ReviewerUserId IS NOT NULL AND NewDueDate IS NOT NULL AND NewDueDate=DATEADD(day,ExtensionDays,OriginalDueDate))
                OR (Status IN(N'Rejected',N'Cancelled') AND ReviewedAt IS NOT NULL AND ReviewerUserId IS NOT NULL AND NewDueDate IS NULL))
        );
        CREATE UNIQUE INDEX UX_LoanRenewals_Pending ON dbo.LoanRenewals(BorrowId) WHERE Status=N'Pending';
        CREATE INDEX IX_LoanRenewals_Borrow ON dbo.LoanRenewals(BorrowId,Status);
        CREATE INDEX IX_BookRequests_Fifo ON dbo.BookRequests(BookId,Status,SubmittedAt,RequestId);
        INSERT dbo.Settings(SettingKey,SettingValue)
        SELECT v.K,v.V FROM (VALUES(N'MaxRenewals',N'1'),(N'RenewalDays',N'7')) v(K,V)
        WHERE NOT EXISTS(SELECT 1 FROM dbo.Settings s WHERE s.SettingKey=v.K);
        """
    };
    private static string[] V20() => new[]
    {
        """
        ALTER TABLE dbo.BorrowReturns ADD
            FineDailyRate DECIMAL(12,2) NOT NULL CONSTRAINT DF_BorrowReturns_FineDailyRate DEFAULT 0,
            FineGraceDays INT NOT NULL CONSTRAINT DF_BorrowReturns_FineGraceDays DEFAULT 0,
            FineCap DECIMAL(12,2) NOT NULL CONSTRAINT DF_BorrowReturns_FineCap DEFAULT 0;
        """,
        """
        ALTER TABLE dbo.BorrowReturns ADD CONSTRAINT CK_BorrowReturns_FinePolicy CHECK (
            FineDailyRate BETWEEN 0 AND 100000 AND FineGraceDays BETWEEN 0 AND 3650 AND FineCap BETWEEN 0 AND 10000000);
        CREATE TABLE dbo.FineAssessments (
            FineId INT IDENTITY PRIMARY KEY,
            BorrowId INT NOT NULL UNIQUE REFERENCES dbo.BorrowReturns(BorrowId),
            ChargeableDays INT NOT NULL CHECK (ChargeableDays > 0),
            Amount DECIMAL(12,2) NOT NULL CHECK (Amount > 0 AND Amount <= 10000000),
            AssessedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
        );
        CREATE TABLE dbo.FineLedgerEntries (
            EntryId INT IDENTITY PRIMARY KEY,
            FineId INT NOT NULL REFERENCES dbo.FineAssessments(FineId),
            OperationId UNIQUEIDENTIFIER NOT NULL UNIQUE,
            Kind NVARCHAR(10) NOT NULL CHECK (Kind IN(N'Payment',N'Waiver')),
            Amount DECIMAL(12,2) NOT NULL CHECK (Amount > 0 AND Amount <= 10000000),
            Reason NVARCHAR(250) NOT NULL CHECK (LEN(LTRIM(RTRIM(Reason)))>0),
            ActorUserId INT NOT NULL,
            CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
        );
        CREATE INDEX IX_FineLedgerEntries_Fine ON dbo.FineLedgerEntries(FineId,EntryId);
        CREATE TABLE dbo.StudentNotifications (
            NotificationId INT IDENTITY PRIMARY KEY,
            StudentId INT NOT NULL REFERENCES dbo.Students(StudentId),
            Kind NVARCHAR(32) NOT NULL CHECK (Kind IN(N'ReservationApproved',N'ReservationPickedUp',N'RequestRejected',N'RequestExpired',N'RequestCancelled',N'RenewalApproved',N'RenewalRejected',N'RenewalCancelled',N'FineAssessed',N'FinePayment',N'FineWaiver')),
            EntityId INT NOT NULL CHECK (EntityId>0),
            CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
            ReadAt DATETIME2 NULL,
            CONSTRAINT UQ_StudentNotifications_Event UNIQUE(StudentId,Kind,EntityId)
        );
        CREATE INDEX IX_StudentNotifications_Recipient ON dbo.StudentNotifications(StudentId,NotificationId DESC);
        INSERT dbo.Settings(SettingKey,SettingValue)
        SELECT v.K,v.V FROM (VALUES(N'FineDailyRate',N'0'),(N'FineGraceDays',N'0'),(N'FineCap',N'0'),(N'FineBlockOutstanding',N'0')) v(K,V)
        WHERE NOT EXISTS(SELECT 1 FROM dbo.Settings s WHERE s.SettingKey=v.K);
        INSERT dbo.RolePermissions(RoleId,PermissionKey)
        SELECT r.RoleId,p.PermissionKey FROM dbo.Roles r
        CROSS JOIN (VALUES(N'BorrowReturnRecordPayment'),(N'BorrowReturnWaiveFine')) p(PermissionKey)
        WHERE r.IsSystem=1 AND (r.Name=N'Admin' OR (r.Name=N'Librarian' AND p.PermissionKey=N'BorrowReturnRecordPayment'))
          AND NOT EXISTS(SELECT 1 FROM dbo.RolePermissions x WHERE x.RoleId=r.RoleId AND x.PermissionKey=p.PermissionKey);
        """
    };
    private static string[] V21() => new[]
    {
        """
        ALTER TABLE dbo.StudentNotifications ADD DeadlineDate DATE NULL;
        """,
        """
        ALTER TABLE dbo.StudentNotifications DROP CONSTRAINT UQ_StudentNotifications_Event;
        ALTER TABLE dbo.StudentNotifications ADD CONSTRAINT UQ_StudentNotifications_Event
            UNIQUE(StudentId,Kind,EntityId,DeadlineDate);
        """,
        """
        DECLARE @kindCheck sysname;
        SELECT @kindCheck=name FROM sys.check_constraints
        WHERE parent_object_id=OBJECT_ID(N'dbo.StudentNotifications')
          AND definition LIKE N'%ReservationApproved%' AND definition LIKE N'%FineWaiver%';
        IF @kindCheck IS NULL THROW 51021, 'Notification kind constraint not found.', 1;
        DECLARE @drop nvarchar(max)=N'ALTER TABLE dbo.StudentNotifications DROP CONSTRAINT '+QUOTENAME(@kindCheck);
        EXEC sys.sp_executesql @drop;
        ALTER TABLE dbo.StudentNotifications ADD CONSTRAINT CK_StudentNotifications_Kind CHECK (
          Kind IN(N'ReservationApproved',N'ReservationPickedUp',N'RequestRejected',N'RequestExpired',N'RequestCancelled',N'RenewalApproved',N'RenewalRejected',N'RenewalCancelled',N'FineAssessed',N'FinePayment',N'FineWaiver',N'LoanDueSoon',N'LoanOverdue',N'PickupDueSoon'));
        ALTER TABLE dbo.StudentNotifications ADD CONSTRAINT CK_StudentNotifications_Deadline CHECK (
          (Kind IN(N'LoanDueSoon',N'LoanOverdue',N'PickupDueSoon') AND DeadlineDate IS NOT NULL)
          OR (Kind NOT IN(N'LoanDueSoon',N'LoanOverdue',N'PickupDueSoon') AND DeadlineDate IS NULL));
        """,
        """
        INSERT dbo.Settings(SettingKey,SettingValue) SELECT N'AutoAllocateReservations',N'0'
        WHERE NOT EXISTS (SELECT 1 FROM dbo.Settings WHERE SettingKey=N'AutoAllocateReservations');
        """
    };
    private static string[] V22() => new[]
    {
        """
        INSERT dbo.BookStatuses(Name,IsBorrowable,IsActive)
        SELECT v.Name,v.IsBorrowable,1
        FROM (VALUES (N'Fair',1),(N'Poor',0),(N'Unusable',0)) v(Name,IsBorrowable)
        WHERE NOT EXISTS (SELECT 1 FROM dbo.BookStatuses s WHERE s.Name=v.Name);
        """
    };
    private static string[] V23() => new[]
    {
        """
        ALTER TABLE dbo.Books ADD InventoryInitialized BIT NOT NULL CONSTRAINT DF_Books_InventoryInitialized DEFAULT 0;
        CREATE TABLE dbo.BookCopies (
            CopyId INT IDENTITY PRIMARY KEY,
            BookId INT NOT NULL REFERENCES dbo.Books(BookId),
            ConditionStatusId INT NULL REFERENCES dbo.BookStatuses(StatusId),
            State NVARCHAR(16) NOT NULL CHECK (State IN(N'Available',N'Borrowed',N'Reserved',N'Unavailable',N'Maintenance',N'Retired')),
            Eligibility NVARCHAR(12) NOT NULL CHECK (Eligibility IN(N'Standard',N'Conditional',N'Blocked')),
            DefectNotes NVARCHAR(500) NULL,
            IsProvisional BIT NOT NULL DEFAULT 0,
            Revision ROWVERSION NOT NULL,
            CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
            CONSTRAINT UQ_BookCopies_Book_Copy UNIQUE(BookId,CopyId),
            CONSTRAINT CK_BookCopies_Eligibility CHECK (
                (State<>N'Available' OR Eligibility<>N'Blocked') AND
                (State<>N'Reserved' OR Eligibility=N'Standard') AND
                (Eligibility=N'Blocked' OR ConditionStatusId IS NOT NULL) AND
                (Eligibility<>N'Conditional' OR (DefectNotes IS NOT NULL AND LEN(LTRIM(RTRIM(DefectNotes)))>0)) AND
                (State<>N'Retired' OR Eligibility=N'Blocked'))
        );
        CREATE INDEX IX_BookCopies_Inventory ON dbo.BookCopies(BookId,State,Eligibility,CopyId);
        ALTER TABLE dbo.BorrowReturns ADD CopyId INT NULL, IssueConditionStatusId INT NULL REFERENCES dbo.BookStatuses(StatusId),
            IssueDefectNotes NVARCHAR(500) NULL, IssueConditionProvisional BIT NOT NULL DEFAULT 0,
            ConditionalAcknowledgedAt DATETIME2 NULL, ReturnDefectNotes NVARCHAR(500) NULL;
        ALTER TABLE dbo.BookRequests ADD CopyId INT NULL;
        """,
        """
        ALTER TABLE dbo.BorrowReturns ADD CONSTRAINT CK_BorrowReturns_CopyReturnNotes CHECK (Status=N'Returned' OR ReturnDefectNotes IS NULL);
        ALTER TABLE dbo.BorrowReturns ADD CONSTRAINT FK_BorrowReturns_PhysicalCopy FOREIGN KEY(BookId,CopyId) REFERENCES dbo.BookCopies(BookId,CopyId);
        CREATE UNIQUE INDEX UX_BorrowReturns_ActiveCopy ON dbo.BorrowReturns(CopyId) WHERE CopyId IS NOT NULL AND Status=N'Borrowed';
        ALTER TABLE dbo.BookRequests ADD CONSTRAINT FK_BookRequests_PhysicalCopy FOREIGN KEY(BookId,CopyId) REFERENCES dbo.BookCopies(BookId,CopyId);
        CREATE UNIQUE INDEX UX_BookRequests_ReadyCopy ON dbo.BookRequests(CopyId) WHERE CopyId IS NOT NULL AND Status=N'Ready';
        CREATE TABLE dbo.BookCopyHistory (
            EventId BIGINT IDENTITY PRIMARY KEY,
            CopyId INT NOT NULL REFERENCES dbo.BookCopies(CopyId),
            Kind NVARCHAR(32) NOT NULL,
            ConditionStatusId INT NULL REFERENCES dbo.BookStatuses(StatusId),
            State NVARCHAR(16) NOT NULL,
            Eligibility NVARCHAR(12) NOT NULL,
            DefectNotes NVARCHAR(500) NULL,
            IsProvisional BIT NOT NULL,
            ActorUserId INT NULL,
            BorrowId INT NULL,
            RequestId INT NULL,
            CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
        );
        CREATE INDEX IX_BookCopyHistory_Copy ON dbo.BookCopyHistory(CopyId,EventId DESC);
        INSERT dbo.Settings(SettingKey,SettingValue) SELECT N'ConditionalLendingEnabled',N'0'
        WHERE NOT EXISTS(SELECT 1 FROM dbo.Settings WHERE SettingKey=N'ConditionalLendingEnabled');
        """,
        """
        CREATE PROCEDURE dbo.SyncBookInventory @BookId INT AS
        BEGIN
            SET NOCOUNT ON;
            IF @@TRANCOUNT=0 THROW 51023, 'Inventory synchronization requires a transaction.', 1;
            IF EXISTS(SELECT 1 FROM dbo.BorrowReturns l LEFT JOIN dbo.BookCopies c ON c.CopyId=l.CopyId AND c.BookId=l.BookId
                WHERE l.BookId=@BookId AND l.Status=N'Borrowed' AND (c.CopyId IS NULL OR c.State<>N'Borrowed'))
                OR EXISTS(SELECT 1 FROM dbo.BookRequests r LEFT JOIN dbo.BookCopies c ON c.CopyId=r.CopyId AND c.BookId=r.BookId
                WHERE r.BookId=@BookId AND r.Status=N'Ready' AND (c.CopyId IS NULL OR c.State<>N'Reserved'))
                OR EXISTS(SELECT 1 FROM dbo.BookCopies c WHERE c.BookId=@BookId AND
                    ((c.State=N'Borrowed' AND NOT EXISTS(SELECT 1 FROM dbo.BorrowReturns l WHERE l.CopyId=c.CopyId AND l.Status=N'Borrowed'))
                    OR (c.State=N'Reserved' AND NOT EXISTS(SELECT 1 FROM dbo.BookRequests r WHERE r.CopyId=c.CopyId AND r.Status=N'Ready'))))
                THROW 51023, 'Physical copy commitments do not match circulation records.', 1;
            DECLARE @total INT, @available INT, @condition INT, @distinct INT;
            SELECT @total=COUNT(*), @distinct=COUNT(DISTINCT ISNULL(ConditionStatusId,0)), @condition=MIN(ConditionStatusId)
            FROM dbo.BookCopies WHERE BookId=@BookId AND State<>N'Retired';
            SELECT @available=COUNT(*) FROM dbo.BookCopies c JOIN dbo.BookStatuses s ON s.StatusId=c.ConditionStatusId
            WHERE c.BookId=@BookId AND c.State=N'Available' AND c.Eligibility=N'Standard' AND s.IsActive=1 AND s.IsBorrowable=1;
            UPDATE dbo.Books SET TotalCopies=@total,AvailableCopies=@available,InventoryInitialized=1,
                StatusId=CASE WHEN @distinct=1 AND @condition IS NOT NULL THEN @condition ELSE StatusId END WHERE BookId=@BookId;
        END;
        """,
        """
        CREATE PROCEDURE dbo.InitializeBookInventory @BookId INT, @Legacy BIT=1, @ActorUserId INT=NULL AS
        BEGIN
            SET NOCOUNT ON;
            IF @@TRANCOUNT=0 THROW 51023, 'Inventory initialization requires a transaction.', 1;
            DECLARE @total INT,@available INT,@condition INT,@lendable BIT,@initialized BIT;
            SELECT @total=b.TotalCopies,@available=b.AvailableCopies,@condition=b.StatusId,@initialized=b.InventoryInitialized,
                   @lendable=CASE WHEN s.IsActive=1 AND s.IsBorrowable=1 THEN 1 ELSE 0 END
            FROM dbo.Books b WITH(UPDLOCK,HOLDLOCK) JOIN dbo.BookStatuses s ON s.StatusId=b.StatusId WHERE b.BookId=@BookId;
            IF @initialized IS NULL THROW 51023, 'Book not found.', 1;
            IF @initialized=1 RETURN;
            IF EXISTS(SELECT 1 FROM dbo.BookCopies WHERE BookId=@BookId) THROW 51023, 'Unexpected existing copy records.', 1;
            DECLARE @borrowed INT=(SELECT COUNT(*) FROM dbo.BorrowReturns WHERE BookId=@BookId AND Status=N'Borrowed');
            DECLARE @reserved INT=(SELECT COUNT(*) FROM dbo.BookRequests WHERE BookId=@BookId AND Status=N'Ready');
            IF CAST(@available AS BIGINT)+@borrowed+@reserved>@total THROW 51023, 'Inventory conflicts with existing commitments.', 1;
            DECLARE @copy INT,@loan INT,@request INT;
            DECLARE loan_cursor CURSOR LOCAL FAST_FORWARD FOR SELECT BorrowId FROM dbo.BorrowReturns WHERE BookId=@BookId AND Status=N'Borrowed' ORDER BY BorrowId;
            OPEN loan_cursor; FETCH NEXT FROM loan_cursor INTO @loan;
            WHILE @@FETCH_STATUS=0
            BEGIN
                INSERT dbo.BookCopies(BookId,ConditionStatusId,State,Eligibility,IsProvisional)
                VALUES(@BookId,@condition,N'Borrowed',CASE WHEN @lendable=1 THEN N'Standard' ELSE N'Blocked' END,1);
                SET @copy=CONVERT(INT,SCOPE_IDENTITY());
                UPDATE dbo.BorrowReturns SET CopyId=@copy,IssueConditionProvisional=1 WHERE BorrowId=@loan;
                INSERT dbo.BookCopyHistory(CopyId,Kind,ConditionStatusId,State,Eligibility,IsProvisional,BorrowId)
                SELECT CopyId,N'LegacyImported',ConditionStatusId,State,Eligibility,IsProvisional,@loan FROM dbo.BookCopies WHERE CopyId=@copy;
                FETCH NEXT FROM loan_cursor INTO @loan;
            END;
            CLOSE loan_cursor; DEALLOCATE loan_cursor;
            DECLARE request_cursor CURSOR LOCAL FAST_FORWARD FOR SELECT RequestId FROM dbo.BookRequests WHERE BookId=@BookId AND Status=N'Ready' ORDER BY RequestId;
            OPEN request_cursor; FETCH NEXT FROM request_cursor INTO @request;
            WHILE @@FETCH_STATUS=0
            BEGIN
                IF @lendable=0 THROW 51023, 'Existing reservation requires reconciliation.', 1;
                INSERT dbo.BookCopies(BookId,ConditionStatusId,State,Eligibility,IsProvisional) VALUES(@BookId,@condition,N'Reserved',N'Standard',1);
                SET @copy=CONVERT(INT,SCOPE_IDENTITY());
                UPDATE dbo.BookRequests SET CopyId=@copy WHERE RequestId=@request;
                INSERT dbo.BookCopyHistory(CopyId,Kind,ConditionStatusId,State,Eligibility,IsProvisional,RequestId)
                SELECT CopyId,N'LegacyImported',ConditionStatusId,State,Eligibility,IsProvisional,@request FROM dbo.BookCopies WHERE CopyId=@copy;
                FETCH NEXT FROM request_cursor INTO @request;
            END;
            CLOSE request_cursor; DEALLOCATE request_cursor;
            DECLARE @i INT=0,@free INT=@total-@borrowed-@reserved;
            WHILE @i<@free
            BEGIN
                DECLARE @standard BIT=CASE WHEN @lendable=1 AND @i<@available THEN 1 ELSE 0 END;
                -- Legacy withheld stock has no reliable physical identity or condition.
                DECLARE @known INT=CASE WHEN @Legacy=0 OR @standard=1 OR (@total=1 AND @lendable=0) THEN @condition ELSE NULL END;
                INSERT dbo.BookCopies(BookId,ConditionStatusId,State,Eligibility,IsProvisional)
                VALUES(@BookId,@known,CASE WHEN @standard=1 THEN N'Available' ELSE N'Unavailable' END,
                       CASE WHEN @standard=1 OR (@Legacy=0 AND @lendable=1) THEN N'Standard' ELSE N'Blocked' END,@Legacy);
                SET @copy=CONVERT(INT,SCOPE_IDENTITY());
                INSERT dbo.BookCopyHistory(CopyId,Kind,ConditionStatusId,State,Eligibility,IsProvisional,ActorUserId)
                SELECT CopyId,CASE WHEN @Legacy=1 THEN N'LegacyImported' ELSE N'Created' END,ConditionStatusId,State,Eligibility,IsProvisional,@ActorUserId FROM dbo.BookCopies WHERE CopyId=@copy;
                SET @i+=1;
            END;
            EXEC dbo.SyncBookInventory @BookId;
        END;
        """,
        """
        -- Replace the aggregate-only guard. A title condition no longer controls
        -- whether another copy can be reserved. Preserve the archive/commitment guard.
        CREATE OR ALTER TRIGGER dbo.TR_Books_ReservationInventory ON dbo.Books AFTER UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF EXISTS(SELECT 1 FROM inserted b WHERE CAST(b.AvailableCopies AS BIGINT)
                +(SELECT COUNT_BIG(*) FROM dbo.BorrowReturns l WHERE l.BookId=b.BookId AND l.Status=N'Borrowed')
                +(SELECT COUNT_BIG(*) FROM dbo.BookRequests r WHERE r.BookId=b.BookId AND r.Status=N'Ready')>b.TotalCopies)
                THROW 51018, 'Inventory conflicts with active loans or reservations.', 1;
            IF EXISTS(SELECT 1 FROM inserted b WHERE b.IsActive=0 AND EXISTS(SELECT 1 FROM dbo.BookRequests r WHERE r.BookId=b.BookId AND r.Status=N'Ready'))
                THROW 51019, 'Release active reservations before archiving.', 1;
            IF EXISTS(SELECT 1 FROM inserted i JOIN deleted d ON d.BookId=i.BookId WHERE d.InventoryInitialized=1 AND i.InventoryInitialized=0)
                THROW 51023, 'Inventory initialization cannot be reversed.', 1;
            IF EXISTS(SELECT 1 FROM inserted b WHERE b.InventoryInitialized=1 AND
                (b.TotalCopies<>(SELECT COUNT(*) FROM dbo.BookCopies c WHERE c.BookId=b.BookId AND c.State<>N'Retired') OR
                 b.AvailableCopies<>(SELECT COUNT(*) FROM dbo.BookCopies c JOIN dbo.BookStatuses s ON s.StatusId=c.ConditionStatusId
                       WHERE c.BookId=b.BookId AND c.State=N'Available' AND c.Eligibility=N'Standard' AND s.IsActive=1 AND s.IsBorrowable=1)))
                THROW 51023, 'Copy inventory must be changed through the inventory operation.', 1;
        END;
        """,
        """
        DECLARE @book INT;
        DECLARE book_cursor CURSOR LOCAL FAST_FORWARD FOR SELECT BookId FROM dbo.Books ORDER BY BookId;
        OPEN book_cursor; FETCH NEXT FROM book_cursor INTO @book;
        WHILE @@FETCH_STATUS=0
        BEGIN
            EXEC dbo.InitializeBookInventory @BookId=@book,@Legacy=1;
            FETCH NEXT FROM book_cursor INTO @book;
        END;
        CLOSE book_cursor; DEALLOCATE book_cursor;
        """
    };
}
