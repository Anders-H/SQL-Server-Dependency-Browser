using System;
using System.Collections.Generic;
using System.Data.SqlClient;

namespace SqlServerDependencyBrowser;

public class SysObject : DbObject
{
    public int SchemaId { get; set; }
    public string SchemaName { get; set; }

    private SysObject(int id, string type, string name, int schemaId, string schemaName) : base(id, name, type)
    {
        SchemaId = schemaId;
        SchemaName = schemaName;
    }

    public static SysObject GetObject(SqlConnection cn, int id, string type)
    {
        using var cmd = new SqlCommand(@"
SELECT o.name, s.schema_id, s.name FROM sys.objects o
JOIN sys.schemas s ON o.schema_id = s.schema_id
WHERE o.object_id = @id AND o.type_desc = @type", cn);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.Parameters.AddWithValue("@type", type);
        using var reader = cmd.ExecuteReader();
        return !reader.Read() ? throw new InvalidOperationException($"Object ID {id} no longer exists or is not visible to this login. Refresh the object list.") : new SysObject(id, type, reader.GetString(0), reader.GetInt32(1), reader.GetString(2));
    }

    public override string ToString() =>
        string.IsNullOrEmpty(SchemaName) ? SqlHelper.QuoteIdentifier(Name)
            : SqlHelper.QuoteIdentifier(SchemaName) + "." + SqlHelper.QuoteIdentifier(Name);

    public List<DbObject> GetDependencies(SqlConnection cn)
    {
        SqlHelper.EnsureMetadataAccess(cn);
        var result = new List<DbObject>();
        // Read both directions and deduplicate column references. External IDs stay nonlocal.
        using var cmd = new SqlCommand(@"
WITH Dependencies AS
(
    SELECT d.*, CASE WHEN referenced_class = 1 AND referenced_server_name IS NULL
        AND (referenced_database_name IS NULL OR referenced_database_name = DB_NAME())
        THEN COALESCE(referenced_id, CASE WHEN referenced_schema_name IS NOT NULL
            AND is_caller_dependent = 0 AND is_ambiguous = 0
            THEN OBJECT_ID(ISNULL(QUOTENAME(referenced_database_name) + '.', '')
                + QUOTENAME(referenced_schema_name) + '.' + QUOTENAME(referenced_entity_name)) END)
        END AS local_referenced_id
    FROM sys.sql_expression_dependencies d
)
SELECT DISTINCT ISNULL(o.object_id, 0),
    CASE WHEN o.object_id IS NOT NULL THEN QUOTENAME(s.name) + '.' + QUOTENAME(o.name)
         ELSE ISNULL(QUOTENAME(d.referenced_server_name) + '.', '')
            + CASE WHEN d.referenced_database_name IS NOT NULL THEN QUOTENAME(d.referenced_database_name) + '.'
                   WHEN d.referenced_server_name IS NOT NULL THEN '.' ELSE '' END
            + CASE WHEN d.referenced_schema_name IS NOT NULL THEN QUOTENAME(d.referenced_schema_name) + '.'
                   WHEN d.referenced_database_name IS NOT NULL OR d.referenced_server_name IS NOT NULL THEN '.' ELSE '' END
            + QUOTENAME(d.referenced_entity_name) END,
    ISNULL(o.type_desc, CASE WHEN d.referenced_server_name IS NOT NULL OR d.referenced_database_name <> DB_NAME()
                           THEN 'EXTERNAL_REFERENCE' WHEN d.referenced_class <> 1 THEN 'NON_OBJECT_REFERENCE'
                           ELSE 'UNRESOLVED_REFERENCE' END)
FROM Dependencies d
LEFT JOIN sys.objects o ON d.local_referenced_id = o.object_id
LEFT JOIN sys.schemas s ON s.schema_id = o.schema_id
WHERE d.referencing_class = 1 AND d.referencing_id = @id
UNION
SELECT o.object_id, QUOTENAME(s.name) + '.' + QUOTENAME(o.name), o.type_desc
FROM Dependencies d
JOIN sys.objects o ON o.object_id = d.referencing_id
JOIN sys.schemas s ON s.schema_id = o.schema_id
WHERE d.referencing_class = 1 AND d.local_referenced_id = @id
UNION
SELECT o.object_id, QUOTENAME(s.name) + '.' + QUOTENAME(o.name), o.type_desc
FROM sys.foreign_keys fk
JOIN sys.objects o ON o.object_id = CASE WHEN fk.parent_object_id = @id
    THEN fk.referenced_object_id ELSE fk.parent_object_id END
JOIN sys.schemas s ON s.schema_id = o.schema_id
WHERE fk.parent_object_id = @id OR fk.referenced_object_id = @id
ORDER BY 2;", cn);
        cmd.Parameters.AddWithValue("@id", Id);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result.Add(new DbObject(reader.GetInt32(0), reader.GetString(1), reader.GetString(2)));
        return result;
    }

    public string GetSource(SqlConnection cn)
    {
        if (Type == "USER_TABLE")
            return "Source not available for table.";
        using var cmd = new SqlCommand("SELECT OBJECT_DEFINITION(object_id) FROM sys.objects WHERE object_id = @id", cn);
        cmd.Parameters.AddWithValue("@id", Id);
        var value = cmd.ExecuteScalar();
        if (value == null)
            throw new InvalidOperationException("The object no longer exists or is not visible to this login.");
        if (value == DBNull.Value)
            throw new InvalidOperationException("The object definition is unavailable. It may be encrypted, unsupported, or hidden by permissions.");
        return (string)value;
    }
}
