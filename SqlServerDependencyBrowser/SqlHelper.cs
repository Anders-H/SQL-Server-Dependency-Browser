using System;
using System.Data;
using System.Data.SqlClient;

namespace SqlServerDependencyBrowser;

public class SqlHelper
{
    // Propagate connection failures so the UI can report the actual cause.
    public static bool TestConnection(SqlConnection cn)
    {
        var alreadyOpen = cn.State == ConnectionState.Open;
        if (!alreadyOpen)
            cn.Open();
        if (!alreadyOpen)
            cn.Close();
        return true;
    }

    public static bool TestConnection(string connectionString)
    {
        using var cn = new SqlConnection(connectionString);
        return TestConnection(cn);
    }

    public static bool CheckVersion(string connectionString)
    {
        using var cn = new SqlConnection(connectionString);
        cn.Open();
        using var cmd = new SqlCommand("SELECT CONVERT(int, SERVERPROPERTY('ProductMajorVersion'))", cn);
        return Convert.ToInt32(cmd.ExecuteScalar()) >= 16; // SQL Server 2022
    }

    public static void EnsureMetadataAccess(SqlConnection cn)
    {
        using var cmd = new SqlCommand(@"
IF ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DEFINITION'), 0) <> 1
    THROW 50000, 'VIEW DEFINITION permission on this database is required to display dependencies reliably.', 1;
SELECT TOP (0) referencing_id FROM sys.sql_expression_dependencies;", cn);
        cmd.ExecuteNonQuery();
    }

    public static string QuoteIdentifier(string name) =>
        "[" + name.Replace("]", "]]") + "]";

    public static bool GetIdAndTypeFromName(SqlConnection cn, string objectName, out int id, out string name, out string type)
    {
        // SQL Server parses quoted multipart identifiers, including dots inside names.
        using var cmd = new SqlCommand(@"
SELECT object_id, name, type_desc FROM sys.objects WHERE object_id = OBJECT_ID(@name)
AND (PARSENAME(@name, 3) IS NULL OR PARSENAME(@name, 3) = DB_NAME())
AND PARSENAME(@name, 4) IS NULL;", cn);
        cmd.Parameters.Add("@name", SqlDbType.NVarChar, 1035).Value = objectName;
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            throw new InvalidOperationException($"Object {objectName} was not found in the current database or is not visible to this login.");
        id = reader.GetInt32(0);
        name = reader.GetString(1);
        type = reader.GetString(2);
        return true;
    }
}
