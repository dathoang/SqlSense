using System;
using System.Collections.Generic;

namespace SqlSense.Core.Completion
{
    /// <summary>One entry of a fixed option list. "|" in <see cref="Text"/> marks the caret after commit.</summary>
    public sealed class StatementOption
    {
        public StatementOption(string text, string description)
        {
            Text = text;
            Description = description;
        }

        public string Text { get; }
        public string Description { get; }
    }

    /// <summary>
    /// Options offered inside BACKUP, RESTORE, DBCC, ALTER DATABASE, ALTER INDEX, UPDATE STATISTICS, SET, hints, OVER (…),
    /// the datepart and style arguments of date functions and CONVERT, and column and
    /// constraint definitions of CREATE TABLE / ALTER TABLE.
    /// </summary>
    public static class StatementOptions
    {
        private static StatementOption O(string text, string description) => new StatementOption(text, description);

        public static readonly Dictionary<string, StatementOption[]> Lists = new Dictionary<string, StatementOption[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["BACKUP"] = new[]
            {
                O("DATABASE", "full or differential backup of a database"),
                O("LOG", "transaction log backup (FULL or BULK_LOGGED recovery only)"),
            },
            ["RESTORE"] = new[]
            {
                O("DATABASE", "restore a database from a backup"),
                O("LOG", "restore a transaction log backup"),
                O("FILELISTONLY FROM", "list the files in a backup (logical names for MOVE)"),
                O("HEADERONLY FROM", "list the backup sets in a backup file"),
                O("VERIFYONLY FROM", "check that a backup is complete and readable"),
                O("LABELONLY FROM", "show the media header"),
            },
            ["BACKUP TO"] = new[]
            {
                O("DISK = N'|'", "backup file; a name without a folder goes to the server's default backup folder"),
                O("URL = N'|'", "Azure Blob Storage or S3-compatible URL"),
            },
            ["RESTORE FROM"] = new[]
            {
                O("DISK = N'|'", "backup file; a name without a folder is read from the server's default backup folder"),
                O("URL = N'|'", "Azure Blob Storage or S3-compatible URL"),
            },
            ["BACKUP WITH"] = new[]
            {
                O("COMPRESSION", "compress the backup"),
                O("COPY_ONLY", "backup outside the regular sequence; doesn't reset the differential base or truncate the log"),
                O("DIFFERENTIAL", "only extents changed since the last full backup"),
                O("CHECKSUM", "verify page checksums and add a backup checksum"),
                O("INIT", "overwrite the backup sets in the file"),
                O("NOINIT", "append to the file (default)"),
                O("FORMAT", "write a new media header (overwrites the whole media set)"),
                O("STATS = 10", "report progress every 10 percent"),
                O("NAME = N'|'", "name of the backup set"),
                O("DESCRIPTION = N'|'", "description of the backup set"),
                O("ENCRYPTION (ALGORITHM = AES_256, SERVER CERTIFICATE = |)", "encrypt the backup with a certificate"),
                O("NO_TRUNCATE", "log backup of a damaged database (tail-log)"),
                O("NORECOVERY", "tail-log backup: leaves the database RESTORING"),
                O("MAXTRANSFERSIZE = 4194304", "bytes per transfer (up to 4 MB)"),
                O("BUFFERCOUNT = 50", "number of I/O buffers"),
                O("BLOCKSIZE = 65536", "physical block size"),
                O("EXPIREDATE = '|'", "date after which the backup set can be overwritten"),
                O("RETAINDAYS = 7", "days before the backup set can be overwritten"),
            },
            ["RESTORE WITH"] = new[]
            {
                O("RECOVERY", "bring the database online (default)"),
                O("NORECOVERY", "leave the database RESTORING for more backups (differential, log)"),
                O("STANDBY = N'|'", "read-only between log restores; undo file path"),
                O("REPLACE", "overwrite an existing database with this name"),
                O("MOVE N'|' TO N''", "put a file (logical name) at a new path"),
                O("STATS = 10", "report progress every 10 percent"),
                O("FILE = 1", "which backup set in the file (see RESTORE HEADERONLY)"),
                O("CHECKSUM", "verify the backup checksum"),
                O("CONTINUE_AFTER_ERROR", "keep restoring past errors"),
                O("STOPAT = '|'", "point-in-time restore of a log backup"),
                O("KEEP_REPLICATION", "keep replication settings"),
                O("RESTRICTED_USER", "only db_owner, dbcreator and sysadmin may connect"),
            },
            ["DBCC"] = new[]
            {
                O("CHECKDB", "check the logical and physical integrity of a database"),
                O("CHECKTABLE", "check the integrity of one table or indexed view"),
                O("CHECKALLOC", "check disk space allocation"),
                O("CHECKCATALOG", "check catalog consistency"),
                O("CHECKCONSTRAINTS", "find rows that violate CHECK or foreign key constraints"),
                O("CHECKIDENT", "show or reseed the identity value of a table"),
                O("SHRINKFILE", "shrink a data or log file"),
                O("SHRINKDATABASE", "shrink all files of a database"),
                O("SHOW_STATISTICS", "show a statistics object's header, density and histogram"),
                O("UPDATEUSAGE", "correct page and row counts"),
                O("OPENTRAN", "oldest active transaction"),
                O("INPUTBUFFER", "last statement sent by a session"),
                O("SQLPERF(LOGSPACE)", "log space used by every database"),
                O("FREEPROCCACHE", "clear the plan cache"),
                O("DROPCLEANBUFFERS", "clear the buffer pool (test servers only)"),
                O("FREESYSTEMCACHE('ALL')", "clear unused cache entries"),
                O("TRACEON", "enable a trace flag"),
                O("TRACEOFF", "disable a trace flag"),
                O("TRACESTATUS", "status of trace flags"),
                O("USEROPTIONS", "SET options of this session"),
                O("CLONEDATABASE", "schema-only copy of a database, for diagnostics"),
            },
            ["DBCC WITH"] = new[]
            {
                O("NO_INFOMSGS", "only report errors"),
                O("ALL_ERRORMSGS", "every error for every object"),
                O("PHYSICAL_ONLY", "faster check of the physical structure only"),
                O("DATA_PURITY", "check column values are in range"),
                O("EXTENDED_LOGICAL_CHECKS", "logical checks of indexed views, XML and spatial indexes"),
                O("TABLOCK", "take locks instead of an internal snapshot"),
                O("ESTIMATEONLY", "estimate tempdb space needed"),
                O("MAXDOP = 4", "limit parallelism"),
            },
            ["ALTER DATABASE"] = new[]
            {
                O("SET", "change a database option"),
                O("SET SINGLE_USER WITH ROLLBACK IMMEDIATE", "disconnect everyone else and allow one connection"),
                O("SET MULTI_USER", "allow all connections again"),
                O("SET OFFLINE WITH ROLLBACK IMMEDIATE", "take the database offline"),
                O("SET ONLINE", "bring the database online"),
                O("SET READ_ONLY", "make the database read-only"),
                O("SET READ_WRITE", "make the database writable"),
                O("MODIFY FILE (NAME = |, SIZE = )", "change size, growth or path of a file"),
                O("ADD FILE (NAME = N'|', FILENAME = N'')", "add a data file"),
                O("ADD LOG FILE (NAME = N'|', FILENAME = N'')", "add a log file"),
                O("MODIFY NAME = |", "rename the database"),
                O("COLLATE |", "change the default collation"),
            },
            ["DATABASE SET"] = new[]
            {
                O("RECOVERY SIMPLE", "log truncates at checkpoint; no log backups"),
                O("RECOVERY FULL", "log kept until backed up; point-in-time restore"),
                O("RECOVERY BULK_LOGGED", "minimally logged bulk operations"),
                O("SINGLE_USER WITH ROLLBACK IMMEDIATE", "one connection; rolls back other sessions"),
                O("RESTRICTED_USER WITH ROLLBACK IMMEDIATE", "only db_owner, dbcreator and sysadmin"),
                O("MULTI_USER", "all connections allowed"),
                O("OFFLINE WITH ROLLBACK IMMEDIATE", "take the database offline"),
                O("ONLINE", "bring the database online"),
                O("READ_ONLY", "read-only"),
                O("READ_WRITE", "writable"),
                O("COMPATIBILITY_LEVEL = 160", "query processor behaviour (160 = SQL Server 2022, 170 = 2025)"),
                O("READ_COMMITTED_SNAPSHOT ON", "read committed uses row versions instead of shared locks"),
                O("ALLOW_SNAPSHOT_ISOLATION ON", "allow SNAPSHOT isolation"),
                O("AUTO_CLOSE OFF", "keep the database open"),
                O("AUTO_SHRINK OFF", "no automatic shrinking"),
                O("AUTO_CREATE_STATISTICS ON", "create statistics automatically"),
                O("AUTO_UPDATE_STATISTICS ON", "update statistics automatically"),
                O("AUTO_UPDATE_STATISTICS_ASYNC ON", "update statistics in the background"),
                O("PAGE_VERIFY CHECKSUM", "detect damaged pages"),
                O("QUERY_STORE = ON", "capture query plans and runtime statistics"),
                O("TRUSTWORTHY OFF", "trust modules impersonating across databases"),
                O("DELAYED_DURABILITY = DISABLED", "transaction log durability"),
                O("CHANGE_TRACKING = ON (CHANGE_RETENTION = 2 DAYS, AUTO_CLEANUP = ON)", "track changed rows"),
                O("ENCRYPTION ON", "transparent data encryption"),
                O("ACCELERATED_DATABASE_RECOVERY = ON", "fast recovery and instant rollback"),
                O("TARGET_RECOVERY_TIME = 60 SECONDS", "indirect checkpoints"),
                O("PARAMETERIZATION FORCED", "parameterize all queries"),
            },
            ["RECOVERY"] = new[]
            {
                O("SIMPLE", "log truncates at checkpoint; no log backups"),
                O("FULL", "log kept until backed up; point-in-time restore"),
                O("BULK_LOGGED", "minimally logged bulk operations"),
            },
            ["ALTER INDEX"] = new[]
            {
                O("REBUILD", "rebuild the index (removes fragmentation, updates its statistics)"),
                O("REBUILD WITH (ONLINE = ON)", "rebuild without blocking (Enterprise edition)"),
                O("REBUILD WITH (SORT_IN_TEMPDB = ON)", "sort in tempdb"),
                O("REBUILD WITH (DATA_COMPRESSION = PAGE)", "rebuild with page compression"),
                O("REBUILD PARTITION = |", "rebuild one partition"),
                O("REORGANIZE", "defragment the leaf level online"),
                O("REORGANIZE WITH (LOB_COMPACTION = ON)", "also compact LOB pages"),
                O("DISABLE", "disable the index"),
                O("SET (ALLOW_PAGE_LOCKS = ON)", "change an index option"),
            },
            ["UPDATE STATISTICS"] = new[]
            {
                O("WITH FULLSCAN", "read every row"),
                O("WITH SAMPLE 25 PERCENT", "read a sample"),
                O("WITH RESAMPLE", "reuse each statistic's last sample rate"),
                O("WITH FULLSCAN, PERSIST_SAMPLE_PERCENT = ON", "keep the full scan rate for automatic updates"),
                O("WITH NORECOMPUTE", "turn off automatic updates for these statistics"),
            },

            // ---- CREATE TABLE / ALTER TABLE: columns and constraints ----
            ["TABLE ELEMENT"] = new[]
            {
                O("CONSTRAINT", "named table constraint: CONSTRAINT name PRIMARY KEY | UNIQUE | FOREIGN KEY | CHECK"),
                O("PRIMARY KEY (|)", "primary key on one or more columns"),
                O("UNIQUE (|)", "unique constraint on one or more columns"),
                O("FOREIGN KEY (|) REFERENCES", "foreign key on one or more columns"),
                O("CHECK (|)", "check constraint"),
                O("INDEX", "inline index: INDEX name [NONCLUSTERED] (columns)"),
            },
            ["COLUMN"] = new[]
            {
                O("NOT NULL", "the column requires a value"),
                O("NULL", "the column allows NULL"),
                O("IDENTITY(1, 1)", "values generated from seed 1, increment 1"),
                O("PRIMARY KEY", "the column is the primary key"),
                O("UNIQUE", "values must be unique"),
                O("DEFAULT", "value used when an INSERT leaves the column out"),
                O("CONSTRAINT", "named constraint on the column"),
                O("REFERENCES", "foreign key to another table"),
                O("CHECK (|)", "condition every row must meet"),
                O("COLLATE", "collation of a character column"),
                O("SPARSE", "optimized storage for mostly-NULL values"),
                O("ROWGUIDCOL", "the table's row GUID column (uniqueidentifier)"),
            },
            ["TABLE CONSTRAINT"] = new[]
            {
                O("PRIMARY KEY (|)", "primary key (clustered by default)"),
                O("PRIMARY KEY CLUSTERED (|)", "clustered primary key"),
                O("PRIMARY KEY NONCLUSTERED (|)", "nonclustered primary key"),
                O("UNIQUE (|)", "unique constraint"),
                O("FOREIGN KEY (|) REFERENCES", "foreign key"),
                O("CHECK (|)", "check constraint"),
            },
            ["ALTER TABLE CONSTRAINT"] = new[]
            {
                O("PRIMARY KEY (|)", "primary key (clustered by default)"),
                O("PRIMARY KEY CLUSTERED (|)", "clustered primary key"),
                O("PRIMARY KEY NONCLUSTERED (|)", "nonclustered primary key"),
                O("UNIQUE (|)", "unique constraint"),
                O("FOREIGN KEY (|) REFERENCES", "foreign key"),
                O("CHECK (|)", "check constraint"),
                O("DEFAULT | FOR", "default constraint: DEFAULT value FOR column"),
            },
            ["COLUMN CONSTRAINT"] = new[]
            {
                O("PRIMARY KEY", "the column is the primary key"),
                O("UNIQUE", "values must be unique"),
                O("DEFAULT", "default value"),
                O("REFERENCES", "foreign key to another table"),
                O("FOREIGN KEY REFERENCES", "foreign key to another table"),
                O("CHECK (|)", "check constraint"),
            },
            ["PRIMARY"] = new[]
            {
                O("KEY", "primary key (clustered by default)"),
                O("KEY CLUSTERED", "clustered primary key"),
                O("KEY NONCLUSTERED", "nonclustered primary key"),
            },
            ["FOREIGN"] = new[] { O("KEY", "foreign key") },
            ["FOREIGN KEY END"] = new[] { O("REFERENCES", "the referenced table and columns") },
            ["DEFAULT END"] = new[] { O("FOR", "the column the default applies to") },
            ["KEY TYPE"] = new[]
            {
                O("CLUSTERED", "clustered index: the table's rows are stored in key order"),
                O("NONCLUSTERED", "separate index structure"),
            },
            ["NOT"] = new[]
            {
                O("NULL", "the column requires a value"),
                O("FOR REPLICATION", "not enforced for replication agents"),
            },
            ["REFERENCES"] = new[]
            {
                O("ON DELETE CASCADE", "deleting the referenced row deletes these rows"),
                O("ON DELETE SET NULL", "deleting the referenced row sets the column to NULL"),
                O("ON DELETE NO ACTION", "deleting a referenced row fails (default)"),
                O("ON UPDATE CASCADE", "changing the referenced key updates these rows"),
                O("NOT FOR REPLICATION", "not enforced for replication agents"),
            },
            ["REFERENCES ON"] = new[]
            {
                O("DELETE", "action when the referenced row is deleted"),
                O("UPDATE", "action when the referenced key changes"),
            },
            ["REFERENTIAL ACTION"] = new[]
            {
                O("CASCADE", "apply the change to these rows too"),
                O("NO ACTION", "fail (default)"),
                O("SET NULL", "set the column to NULL"),
                O("SET DEFAULT", "set the column to its default"),
            },
            ["SET ACTION"] = new[]
            {
                O("NULL", "set the column to NULL"),
                O("DEFAULT", "set the column to its default"),
            },
            ["NO"] = new[] { O("ACTION", "fail (default)") },
            ["ALTER TABLE"] = new[]
            {
                O("ADD", "add columns or constraints"),
                O("ADD CONSTRAINT", "add a named constraint"),
                O("ALTER COLUMN", "change a column's type or nullability"),
                O("DROP COLUMN", "remove columns"),
                O("DROP CONSTRAINT", "remove a constraint"),
                O("WITH CHECK ADD CONSTRAINT", "add a constraint, checking existing rows"),
                O("WITH NOCHECK ADD CONSTRAINT", "add a constraint without checking existing rows"),
                O("NOCHECK CONSTRAINT", "disable constraints"),
                O("WITH CHECK CHECK CONSTRAINT", "enable constraints and check existing rows (trusted)"),
                O("ENABLE TRIGGER", "enable triggers"),
                O("DISABLE TRIGGER", "disable triggers"),
                O("REBUILD", "rebuild the table (heap or clustered index)"),
                O("SWITCH TO", "move the data to another table or partition"),
            },
            ["ALTER TABLE WITH"] = new[]
            {
                O("CHECK", "check existing rows"),
                O("NOCHECK", "don't check existing rows"),
            },
            ["ALTER TABLE WITH CHECK"] = new[]
            {
                O("ADD CONSTRAINT", "add a named constraint"),
                O("CHECK CONSTRAINT", "enable constraints"),
            },
            ["ALTER TABLE ALTER"] = new[] { O("COLUMN", "change a column's type or nullability") },
            ["ALTER TABLE DROP"] = new[]
            {
                O("COLUMN", "remove columns"),
                O("CONSTRAINT", "remove a constraint"),
                O("COLUMN IF EXISTS", "remove columns that exist"),
                O("CONSTRAINT IF EXISTS", "remove a constraint if it exists"),
            },
            ["ALTER COLUMN"] = new[]
            {
                O("NOT NULL", "the column requires a value"),
                O("NULL", "the column allows NULL"),
                O("COLLATE", "collation of a character column"),
            },
            ["CONSTRAINT"] = new[] { O("CONSTRAINT", "constraints of the table") },
            ["TRIGGER"] = new[] { O("TRIGGER", "triggers of the table") },
            // First argument of DATEADD / DATEDIFF / DATEDIFF_BIG / DATETRUNC / DATE_BUCKET.
            ["DATEADD"] = DateParts(false),
            // First argument of DATEPART / DATENAME (also WEEKDAY, ISO_WEEK, TZOFFSET).
            ["DATEPART"] = DateParts(true),
            // Third argument of CONVERT / TRY_CONVERT to or from a date.
            ["CONVERT STYLE"] = new[]
            {
                O("103", "date style: dd/mm/yyyy (British/French)"),
                O("112", "date style: yyyymmdd (ISO)"),
                O("120", "date style: yyyy-mm-dd hh:mi:ss (ODBC canonical)"),
                O("121", "date style: yyyy-mm-dd hh:mi:ss.mmm (ODBC canonical with ms)"),
                O("23", "date style: yyyy-mm-dd"),
                O("126", "date style: yyyy-mm-ddThh:mi:ss.mmm (ISO 8601)"),
                O("127", "date style: ISO 8601 with time zone Z"),
                O("101", "date style: mm/dd/yyyy (US)"),
                O("104", "date style: dd.mm.yyyy (German)"),
                O("105", "date style: dd-mm-yyyy (Italian)"),
                O("106", "date style: dd mon yyyy"),
                O("108", "time style: hh:mi:ss"),
                O("110", "date style: mm-dd-yyyy"),
                O("111", "date style: yyyy/mm/dd (Japan)"),
                O("113", "date style: dd mon yyyy hh:mi:ss:mmm"),
                O("114", "time style: hh:mi:ss:mmm"),
                O("100", "date style: mon dd yyyy hh:miAM (default)"),
                O("3", "date style: dd/mm/yy"),
            },
            ["TABLE HINT"] = new[]
            {
                O("NOLOCK", "read uncommitted data without shared locks (dirty reads)"),
                O("READPAST", "skip locked rows"),
                O("UPDLOCK", "take update locks, held until the end of the transaction"),
                O("ROWLOCK", "use row locks"),
                O("HOLDLOCK", "hold shared locks until the end of the transaction (SERIALIZABLE)"),
                O("TABLOCK", "lock the whole table (shared)"),
                O("TABLOCKX", "lock the whole table (exclusive)"),
                O("PAGLOCK", "use page locks"),
                O("XLOCK", "take exclusive locks"),
                O("NOWAIT", "fail at once instead of waiting for a lock"),
                O("INDEX(|)", "use this index"),
                O("FORCESEEK", "use an index seek"),
                O("FORCESCAN", "use a scan"),
                O("READCOMMITTED", "READ COMMITTED for this table"),
                O("READCOMMITTEDLOCK", "READ COMMITTED with locks even under read-committed snapshot"),
                O("REPEATABLEREAD", "REPEATABLE READ for this table"),
                O("SERIALIZABLE", "SERIALIZABLE for this table"),
                O("SNAPSHOT", "SNAPSHOT for this table (memory-optimized tables)"),
                O("NOEXPAND", "use the indexed view's index"),
            },
            ["QUERY HINT"] = new[]
            {
                O("RECOMPILE", "compile a new plan on every run"),
                O("OPTIMIZE FOR UNKNOWN", "plan for average values instead of the sniffed parameters"),
                O("MAXDOP 1", "maximum degree of parallelism"),
                O("MAXRECURSION 0", "recursion limit of a recursive CTE (0 = none)"),
                O("OPTIMIZE FOR (@| UNKNOWN)", "plan for an average value of one parameter"),
                O("USE HINT ('DISABLE_PARAMETER_SNIFFING')", "ignore parameter values when compiling"),
                O("USE HINT ('FORCE_LEGACY_CARDINALITY_ESTIMATION')", "use the pre-2014 cardinality estimator"),
                O("FORCE ORDER", "join in the order written"),
                O("HASH JOIN", "use hash joins"),
                O("LOOP JOIN", "use nested-loop joins"),
                O("MERGE JOIN", "use merge joins"),
                O("HASH GROUP", "aggregate with hashing"),
                O("ORDER GROUP", "aggregate by sorting"),
                O("KEEPFIXED PLAN", "don't recompile when statistics change"),
                O("FAST 10", "return the first rows quickly"),
                O("MAX_GRANT_PERCENT = 10", "cap the memory grant"),
                O("NO_PERFORMANCE_SPOOL", "no spool operators"),
            },
            ["OVER"] = new[]
            {
                O("PARTITION BY", "restart the window for each group"),
                O("ORDER BY", "order of rows in the window"),
            },
            ["OVER PARTITION"] = new[] { O("ORDER BY", "order of rows in the window") },
            ["OVER ORDER"] = WindowOrder(true),
            ["OVER FRAME"] = WindowOrder(false),
            ["SET"] = new[]
            {
                O("NOCOUNT ON", "don't send row counts"),
                O("XACT_ABORT ON", "roll back the whole transaction on a run-time error"),
                O("TRANSACTION ISOLATION LEVEL", "isolation level of the session"),
                O("STATISTICS IO, TIME ON", "show reads and CPU/elapsed time per statement"),
                O("STATISTICS IO ON", "show reads per statement"),
                O("STATISTICS TIME ON", "show CPU and elapsed time"),
                O("STATISTICS XML ON", "return the actual execution plan"),
                O("IDENTITY_INSERT | ON", "allow explicit values in an identity column"),
                O("ANSI_NULLS ON", "= NULL is never true (required for indexed views, filtered indexes)"),
                O("QUOTED_IDENTIFIER ON", "double quotes delimit identifiers"),
                O("ANSI_PADDING ON", "keep trailing blanks"),
                O("ANSI_WARNINGS ON", "errors/warnings for divide by zero, truncation, NULL in aggregates"),
                O("ARITHABORT ON", "end a query on overflow or divide by zero"),
                O("CONCAT_NULL_YIELDS_NULL ON", "'a' + NULL is NULL"),
                O("IMPLICIT_TRANSACTIONS OFF", "statements don't open transactions implicitly"),
                O("DATEFORMAT dmy", "order of day, month, year in date strings"),
                O("DATEFIRST 1", "first day of the week (1 = Monday)"),
                O("LANGUAGE us_english", "session language (date names, formats)"),
                O("LOCK_TIMEOUT 5000", "milliseconds to wait for a lock (-1 = forever)"),
                O("DEADLOCK_PRIORITY LOW", "this session is the preferred deadlock victim"),
                O("ROWCOUNT 0", "stop after n rows (0 = no limit)"),
                O("NOEXEC ON", "compile without running"),
                O("SHOWPLAN_XML ON", "return the estimated plan instead of running"),
                O("CONTEXT_INFO 0x", "session context bytes"),
            },
            ["ON OFF"] = new[] { O("ON", "turn the option on"), O("OFF", "turn the option off") },
            ["ISOLATION LEVEL"] = new[]
            {
                O("READ COMMITTED", "default: no dirty reads"),
                O("READ UNCOMMITTED", "dirty reads, like NOLOCK on every table"),
                O("REPEATABLE READ", "rows read can't change until the end of the transaction"),
                O("SNAPSHOT", "consistent view as of the start of the transaction (needs ALLOW_SNAPSHOT_ISOLATION)"),
                O("SERIALIZABLE", "no phantom rows: range locks"),
            },
        };

        private static StatementOption[] WindowOrder(bool direction)
        {
            var frames = new List<StatementOption>
            {
                O("ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW", "running total frame"),
                O("ROWS BETWEEN | PRECEDING AND CURRENT ROW", "moving window of n previous rows"),
                O("ROWS BETWEEN CURRENT ROW AND UNBOUNDED FOLLOWING", "from this row to the end"),
                O("ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING", "whole partition (LAST_VALUE)"),
                O("RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW", "default frame: ties share a value"),
            };
            if (direction)
            {
                frames.Insert(0, O("DESC", "descending"));
                frames.Insert(1, O("ASC", "ascending"));
            }
            return frames.ToArray();
        }

        private static StatementOption[] DateParts(bool extract)
        {
            var parts = new List<StatementOption>
            {
                O("DAY", "datepart: day (dd, d)"),
                O("MONTH", "datepart: month (mm, m)"),
                O("YEAR", "datepart: year (yy, yyyy)"),
                O("HOUR", "datepart: hour (hh)"),
                O("MINUTE", "datepart: minute (mi, n)"),
                O("SECOND", "datepart: second (ss, s)"),
                O("WEEK", "datepart: week (wk, ww)"),
                O("QUARTER", "datepart: quarter (qq, q)"),
                O("DAYOFYEAR", "datepart: day of the year (dy, y)"),
                O("MILLISECOND", "datepart: millisecond (ms)"),
                O("MICROSECOND", "datepart: microsecond (mcs)"),
                O("NANOSECOND", "datepart: nanosecond (ns)"),
            };
            if (extract)
            {
                parts.Insert(7, O("WEEKDAY", "datepart: day of the week (dw, w)"));
                parts.Add(O("ISO_WEEK", "datepart: ISO 8601 week (isowk, isoww)"));
                parts.Add(O("TZOFFSET", "datepart: time zone offset in minutes (tz)"));
            }
            return parts.ToArray();
        }
    }
}
