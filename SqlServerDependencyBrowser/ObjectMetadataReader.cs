using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SqlServerDependencyBrowser;

public sealed class MetadataProperty
{
    public string Section { get; }
    public string Name { get; }
    public string Value { get; }

    public MetadataProperty(string section, string name, string value)
    {
        Section = section;
        Name = name;
        Value = value;
    }
}

public sealed class ObjectMetadata
{
    public List<MetadataProperty> Properties { get; } = new List<MetadataProperty>();
    public List<string> Errors { get; } = new List<string>();

    public void Add(string section, string name, string value) =>
        Properties.Add(new MetadataProperty(section, name, value));
}

public static class ObjectMetadataReader
{
    public static async Task<ObjectMetadata> LoadAsync(string connectionString, DbObject obj, CancellationToken cancellationToken)
    {
        using var cn = new SqlConnection(connectionString);
        await cn.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await LoadAsync(cn, obj, cancellationToken).ConfigureAwait(false);
    }

    // This overload also lets an existing security context inspect its own visible metadata.
    public static async Task<ObjectMetadata> LoadAsync(SqlConnection cn, DbObject obj, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using (var access = new SqlCommand(@"
IF ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DEFINITION'), 0) <> 1
    THROW 50000, 'VIEW DEFINITION permission on this database is required to display object properties reliably.', 1;", cn))
            await access.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        var result = new ObjectMetadata();
        result.Add("Connection", "Server", cn.DataSource);
        result.Add("Connection", "Database", cn.Database);
        result.Add("Connection", "Metadata scope", "Catalog metadata visible to the current login. Runtime performance and application data are not queried.");
        var name = "";
        // Validate identity before fetching details: an old tree node may refer to a dropped object.
        using (var command = new SqlCommand(@"
SELECT o.*, QUOTENAME(s.name) + '.' + QUOTENAME(o.name) AS qualified_name,
    s.name AS schema_name, USER_NAME(COALESCE(o.principal_id, s.principal_id)) AS owner_name,
    QUOTENAME(OBJECT_SCHEMA_NAME(o.parent_object_id)) + '.' + QUOTENAME(OBJECT_NAME(o.parent_object_id)) AS parent_name
FROM sys.objects o JOIN sys.schemas s ON o.schema_id = s.schema_id
WHERE o.object_id = @id AND o.type_desc = @type;", cn))
        {
            command.Parameters.Add("@id", SqlDbType.Int).Value = obj.Id;
            command.Parameters.Add("@type", SqlDbType.NVarChar, 60).Value = obj.Type;
            using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException($"Object ID {obj.Id} no longer exists or is not visible to this login. Refresh the object list.");
            name = reader.GetString(reader.GetOrdinal("qualified_name"));
            AddRow(result, "Object", "", reader);
        }

        // Read column names and values dynamically. SELECT alias.* is intentional here:
        // newly added catalog fields are displayed without relying on fixed ordinals.
        var sections = new List<Section>
        {
            new Section("Schema", "SELECT s.* FROM sys.schemas s JOIN sys.objects o ON o.schema_id = s.schema_id WHERE o.object_id = @id", "name"),
            new Section("Object flags", @"SELECT
OBJECTPROPERTYEX(@id, 'IsEncrypted') AS is_encrypted,
OBJECTPROPERTYEX(@id, 'IsSchemaBound') AS is_schema_bound,
OBJECTPROPERTYEX(@id, 'IsDeterministic') AS is_deterministic,
OBJECTPROPERTYEX(@id, 'IsPrecise') AS is_precise,
OBJECTPROPERTYEX(@id, 'IsIndexable') AS is_indexable,
OBJECTPROPERTYEX(@id, 'IsIndexed') AS is_indexed,
OBJECTPROPERTYEX(@id, 'TableHasPrimaryKey') AS table_has_primary_key,
OBJECTPROPERTYEX(@id, 'TableHasForeignKey') AS table_has_foreign_key,
OBJECTPROPERTYEX(@id, 'TableHasIdentity') AS table_has_identity"),
            new Section("Extended properties", @"SELECT ep.*,
CASE ep.class WHEN 1 THEN COL_NAME(ep.major_id, ep.minor_id)
WHEN 2 THEN (SELECT name FROM sys.parameters WHERE object_id = ep.major_id AND parameter_id = ep.minor_id)
WHEN 7 THEN (SELECT name FROM sys.indexes WHERE object_id = ep.major_id AND index_id = ep.minor_id) END AS target_name
FROM sys.extended_properties ep WHERE ep.class IN (1, 2, 7) AND ep.major_id = @id
ORDER BY ep.class, ep.minor_id, ep.name", "class_desc", "minor_id", "name"),
            new Section("Explicit permissions", @"SELECT p.*, grantee.name AS grantee_name, grantor.name AS grantor_name,
COL_NAME(p.major_id, p.minor_id) AS column_name
FROM sys.database_permissions p
LEFT JOIN sys.database_principals grantee ON grantee.principal_id = p.grantee_principal_id
LEFT JOIN sys.database_principals grantor ON grantor.principal_id = p.grantor_principal_id
WHERE p.class = 1 AND p.major_id = @id ORDER BY grantee.name, p.minor_id, p.permission_name", "grantee_name", "minor_id", "permission_name"),
            new Section("Effective permissions (current login)", "SELECT p.* FROM sys.fn_my_permissions(@name, 'OBJECT') p ORDER BY subentity_name, permission_name", "subentity_name", "permission_name"),
            new Section("Recorded outgoing dependencies", @"SELECT d.*,
QUOTENAME(OBJECT_SCHEMA_NAME(d.referenced_id)) + '.' + QUOTENAME(OBJECT_NAME(d.referenced_id)) AS local_referenced_name
FROM sys.sql_expression_dependencies d WHERE d.referencing_class = 1 AND d.referencing_id = @id
ORDER BY d.referenced_server_name, d.referenced_database_name, d.referenced_schema_name, d.referenced_entity_name, d.referencing_minor_id", "referenced_entity_name", "referencing_minor_id", "referenced_minor_id"),
            new Section("Recorded incoming dependencies", @"SELECT d.*,
QUOTENAME(OBJECT_SCHEMA_NAME(d.referencing_id)) + '.' + QUOTENAME(OBJECT_NAME(d.referencing_id)) AS referencing_name
FROM sys.sql_expression_dependencies d WHERE d.referenced_class = 1 AND d.referenced_id = @id
ORDER BY d.referencing_id, d.referencing_minor_id", "referencing_name", "referencing_minor_id", "referenced_minor_id")
        };

        var hasColumns = obj.Type == "USER_TABLE" || obj.Type == "VIEW"
            || obj.Type == "SQL_TABLE_VALUED_FUNCTION" || obj.Type == "SQL_INLINE_TABLE_VALUED_FUNCTION";
        var hasModule = obj.Type == "VIEW" || obj.Type == "SQL_STORED_PROCEDURE" || obj.Type == "SQL_TRIGGER"
            || obj.Type == "SQL_SCALAR_FUNCTION" || obj.Type == "SQL_TABLE_VALUED_FUNCTION" || obj.Type == "SQL_INLINE_TABLE_VALUED_FUNCTION";
        if (hasModule)
            sections.Add(new Section("SQL module", @"SELECT m.*, USER_NAME(m.execute_as_principal_id) AS execute_as_user
FROM sys.sql_modules m WHERE m.object_id = @id"));
        if (obj.Type == "SQL_STORED_PROCEDURE")
            sections.Add(new Section("Procedure", "SELECT p.* FROM sys.procedures p WHERE p.object_id = @id"));
        if (obj.Type.Contains("FUNCTION") || obj.Type == "SQL_STORED_PROCEDURE")
        {
            sections.Add(new Section("Parameters and return value", @"SELECT p.*,
QUOTENAME(SCHEMA_NAME(t.schema_id)) + '.' + QUOTENAME(t.name) AS data_type_name,
SCHEMA_NAME(x.schema_id) AS xml_schema_name, x.name AS xml_collection_name
FROM sys.parameters p JOIN sys.types t ON t.user_type_id = p.user_type_id
LEFT JOIN sys.xml_schema_collections x ON x.xml_collection_id = p.xml_collection_id
WHERE p.object_id = @id ORDER BY p.parameter_id", "parameter_id", "name"));
            result.Add("Parameters and return value", "Default values", "SQL Server does not populate catalog defaults for Transact-SQL parameters. Consult SQL module / definition for declared defaults. Parameter 0 represents a scalar function's return value.");
        }
        if (obj.Type == "USER_TABLE")
        {
            sections.Add(new Section("Table", "SELECT t.* FROM sys.tables t WHERE t.object_id = @id"));
            sections.Add(new Section("Temporal periods", @"SELECT p.*, COL_NAME(p.object_id, p.start_column_id) AS start_column_name,
COL_NAME(p.object_id, p.end_column_id) AS end_column_name FROM sys.periods p WHERE p.object_id = @id", "name"));
            sections.Add(new Section("Change tracking", "SELECT c.* FROM sys.change_tracking_tables c WHERE c.object_id = @id"));
        }
        if (obj.Type == "VIEW")
            sections.Add(new Section("View", "SELECT v.* FROM sys.views v WHERE v.object_id = @id"));
        if (obj.Type == "SQL_TRIGGER")
        {
            sections.Add(new Section("Trigger", "SELECT t.* FROM sys.triggers t WHERE t.object_id = @id"));
            sections.Add(new Section("Trigger events", "SELECT e.* FROM sys.trigger_events e WHERE e.object_id = @id ORDER BY e.type_desc", "type_desc"));
        }
        if (obj.Type == "SYNONYM")
            sections.Add(new Section("Synonym", "SELECT s.* FROM sys.synonyms s WHERE s.object_id = @id"));
        if (obj.Type == "SEQUENCE_OBJECT")
            sections.Add(new Section("Sequence", "SELECT s.* FROM sys.sequences s WHERE s.object_id = @id"));
        if (obj.Type == "CHECK_CONSTRAINT")
            sections.Add(new Section("Check constraint", "SELECT c.* FROM sys.check_constraints c WHERE c.object_id = @id"));
        if (obj.Type == "DEFAULT_CONSTRAINT")
            sections.Add(new Section("Default constraint", "SELECT c.* FROM sys.default_constraints c WHERE c.object_id = @id"));
        if (obj.Type == "FOREIGN_KEY_CONSTRAINT")
            sections.Add(new Section("Foreign key", "SELECT f.* FROM sys.foreign_keys f WHERE f.object_id = @id"));
        if (obj.Type == "PRIMARY_KEY_CONSTRAINT" || obj.Type == "UNIQUE_CONSTRAINT")
            sections.Add(new Section("Key constraint", "SELECT k.* FROM sys.key_constraints k WHERE k.object_id = @id"));
        if (hasColumns || obj.Type.Contains("FUNCTION") || obj.Type == "SQL_STORED_PROCEDURE")
            sections.Add(new Section("Data types", @"SELECT DISTINCT t.* FROM sys.types t
WHERE t.user_type_id IN (SELECT user_type_id FROM sys.columns WHERE object_id = @id
UNION SELECT user_type_id FROM sys.parameters WHERE object_id = @id) ORDER BY t.name", "name"));
        if (hasColumns)
        {
            sections.Add(new Section("Columns", @"SELECT c.*,
QUOTENAME(SCHEMA_NAME(t.schema_id)) + '.' + QUOTENAME(t.name) AS data_type_name,
OBJECT_DEFINITION(c.default_object_id) AS default_definition,
SCHEMA_NAME(x.schema_id) AS xml_schema_name, x.name AS xml_collection_name
FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
LEFT JOIN sys.xml_schema_collections x ON x.xml_collection_id = c.xml_collection_id
WHERE c.object_id = @id ORDER BY c.column_id", "column_id", "name"));
            sections.Add(new Section("Identity columns", "SELECT c.* FROM sys.identity_columns c WHERE c.object_id = @id ORDER BY c.column_id", "name"));
            sections.Add(new Section("Computed columns", "SELECT c.* FROM sys.computed_columns c WHERE c.object_id = @id ORDER BY c.column_id", "name"));
            sections.Add(new Section("Masked columns", "SELECT c.* FROM sys.masked_columns c WHERE c.object_id = @id AND c.is_masked = 1 ORDER BY c.column_id", "name"));
            sections.Add(new Section("Check constraints", "SELECT c.* FROM sys.check_constraints c WHERE c.parent_object_id = @id ORDER BY c.name", "name"));
            sections.Add(new Section("Default constraints", "SELECT c.* FROM sys.default_constraints c WHERE c.parent_object_id = @id ORDER BY c.name", "name"));
            sections.Add(new Section("Keys", "SELECT k.* FROM sys.key_constraints k WHERE k.parent_object_id = @id ORDER BY k.name", "name"));
            sections.Add(new Section("Foreign keys (both directions)", @"SELECT f.*,
QUOTENAME(OBJECT_SCHEMA_NAME(f.parent_object_id)) + '.' + QUOTENAME(OBJECT_NAME(f.parent_object_id)) AS parent_name,
QUOTENAME(OBJECT_SCHEMA_NAME(f.referenced_object_id)) + '.' + QUOTENAME(OBJECT_NAME(f.referenced_object_id)) AS referenced_name
FROM sys.foreign_keys f WHERE f.parent_object_id = @id OR f.referenced_object_id = @id ORDER BY f.name", "name"));
            sections.Add(new Section("Foreign key columns", @"SELECT c.*, OBJECT_NAME(c.constraint_object_id) AS constraint_name,
COL_NAME(c.parent_object_id, c.parent_column_id) AS parent_column_name,
COL_NAME(c.referenced_object_id, c.referenced_column_id) AS referenced_column_name
FROM sys.foreign_key_columns c WHERE c.parent_object_id = @id OR c.referenced_object_id = @id
ORDER BY c.constraint_object_id, c.constraint_column_id", "constraint_name", "constraint_column_id"));
            sections.Add(new Section("Attached triggers", "SELECT t.* FROM sys.triggers t WHERE t.parent_id = @id ORDER BY t.name", "name"));
            sections.Add(new Section("Indexes", @"SELECT i.*, ds.name AS data_space_name, ds.type_desc AS data_space_type
FROM sys.indexes i LEFT JOIN sys.data_spaces ds ON ds.data_space_id = i.data_space_id
WHERE i.object_id = @id ORDER BY i.index_id", "index_id", "name"));
            sections.Add(new Section("Index columns", @"SELECT c.*, i.name AS index_name, COL_NAME(c.object_id, c.column_id) AS column_name
FROM sys.index_columns c JOIN sys.indexes i ON i.object_id = c.object_id AND i.index_id = c.index_id
WHERE c.object_id = @id ORDER BY c.index_id, c.index_column_id", "index_name", "index_column_id", "column_name"));
            sections.Add(new Section("Statistics", "SELECT s.*, STATS_DATE(s.object_id, s.stats_id) AS last_updated FROM sys.stats s WHERE s.object_id = @id ORDER BY s.stats_id", "stats_id", "name"));
            sections.Add(new Section("Statistics columns", @"SELECT c.*, s.name AS statistics_name, COL_NAME(c.object_id, c.column_id) AS column_name
FROM sys.stats_columns c JOIN sys.stats s ON s.object_id = c.object_id AND s.stats_id = c.stats_id
WHERE c.object_id = @id ORDER BY c.stats_id, c.stats_column_id", "statistics_name", "stats_column_id", "column_name"));
            sections.Add(new Section("Partitions (row counts are approximate)", "SELECT p.* FROM sys.partitions p WHERE p.object_id = @id ORDER BY p.index_id, p.partition_number", "index_id", "partition_number"));
            sections.Add(new Section("Storage allocation", @"SELECT a.*, p.index_id, p.partition_number,
a.total_pages * CONVERT(bigint, 8) AS reserved_kb, a.used_pages * CONVERT(bigint, 8) AS used_kb
FROM sys.partitions p JOIN sys.allocation_units a ON
(a.type IN (1, 3) AND a.container_id = p.hobt_id) OR (a.type = 2 AND a.container_id = p.partition_id)
WHERE p.object_id = @id ORDER BY p.index_id, p.partition_number, a.type", "index_id", "partition_number", "type_desc"));
            sections.Add(new Section("Full-text index", "SELECT i.* FROM sys.fulltext_indexes i WHERE i.object_id = @id"));
            sections.Add(new Section("Full-text columns", "SELECT c.*, COL_NAME(c.object_id, c.column_id) AS column_name FROM sys.fulltext_index_columns c WHERE c.object_id = @id ORDER BY c.column_id", "column_name"));
            sections.Add(new Section("XML indexes", "SELECT i.* FROM sys.xml_indexes i WHERE i.object_id = @id ORDER BY i.index_id", "name"));
            sections.Add(new Section("Spatial indexes", "SELECT i.* FROM sys.spatial_indexes i WHERE i.object_id = @id ORDER BY i.index_id", "name"));
            sections.Add(new Section("Spatial tessellation", "SELECT t.* FROM sys.spatial_index_tessellations t WHERE t.object_id = @id ORDER BY t.index_id", "index_id"));
            sections.Add(new Section("Security predicates", "SELECT p.* FROM sys.security_predicates p WHERE p.target_object_id = @id ORDER BY p.object_id, p.security_predicate_id", "object_id", "security_predicate_id"));
        }

        foreach (var section in sections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var command = new SqlCommand(section.Sql, cn);
                command.Parameters.Add("@id", SqlDbType.Int).Value = obj.Id;
                command.Parameters.Add("@name", SqlDbType.NVarChar, 517).Value = name;
                using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                var count = 0;
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var prefix = string.Join(" / ", section.Keys.Select(key => key + "=" + FormatValue(reader[key])));
                    AddRow(result, section.Name, prefix, reader);
                    count++;
                    if (section.Name == "SQL module" && reader["definition"] == DBNull.Value)
                        ReportError(result, section.Name, "The SQL definition is unavailable. It may be encrypted or hidden by permissions.");
                }
                if (count == 0)
                    result.Add(section.Name, "Status", "No metadata rows returned (none recorded, not applicable, or not visible to this login).");
            }
            catch (SqlException ex) when (!cancellationToken.IsCancellationRequested && cn.State == ConnectionState.Open)
            {
                // A restricted/unsupported section must not hide other successfully fetched metadata.
                ReportError(result, section.Name, ex.Message);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    private static void ReportError(ObjectMetadata result, string section, string message)
    {
        result.Errors.Add(section + ": " + message);
        result.Add(section, "Error", message);
    }

    private static void AddRow(ObjectMetadata result, string section, string prefix, SqlDataReader reader)
    {
        for (var field = 0; field < reader.FieldCount; field++)
            result.Add(section, string.IsNullOrEmpty(prefix) ? reader.GetName(field) : prefix + " / " + reader.GetName(field), FormatValue(reader.GetValue(field)));
    }

    private static string FormatValue(object value)
    {
        if (value == null || value == DBNull.Value)
            return "(NULL)";
        if (value is byte[] bytes)
            return "0x" + BitConverter.ToString(bytes).Replace("-", "");
        if (value is DateTime date)
            return date.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture);
        return Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private sealed class Section
    {
        public string Name { get; }
        public string Sql { get; }
        public string[] Keys { get; }

        public Section(string name, string sql, params string[] keys)
        {
            Name = name;
            Sql = sql;
            Keys = keys;
        }
    }
}
