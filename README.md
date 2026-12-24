# SQL Server Dependency Browser

SQL Server Dependency Browser is a Windows desktop application for exploring how objects in a SQL Server database relate to one another. It presents database objects in an expandable tree and lets you follow their relationships, inspect object metadata, and read available SQL definitions.

The application helps developers and database administrators understand an unfamiliar database, investigate the objects involved in a feature, and identify related objects before changing a table, view, procedure, or function. It reads database metadata rather than executing the stored procedures or functions being inspected, and it does not modify database objects or application data.

## Install

Version 1.5 can be downloaded from the following link:

- [SqlServerDepBrowser.exe](http://winsoft.se/files/SqlServerDepBrowser.exe)
- [Compressed version (zip)](http://winsoft.se/files/SqlServerDepBrowser.zip)

## Browsing database objects

After connecting, the main window groups user-defined objects into these folders:

| Folder | Objects shown |
| --- | --- |
| Check Constraints | Constraints that validate values using SQL expressions. |
| Functions - Scalar | SQL functions that return a single value. |
| Stored Procedures | SQL stored procedures. |
| Functions - Table Valued | Both inline and multi-statement SQL table-valued functions. |
| Tables | User tables. |
| Triggers | SQL triggers represented as schema-scoped objects. |
| Views | Views defined in the database. |

Objects are displayed with schema-qualified names, such as `[sales].[Orders]`, so objects with the same name in different schemas can be distinguished. Names containing spaces, dots, or closing brackets are handled as SQL identifiers. Microsoft-supplied objects are excluded from the initial object list.

Expand an object to load its related objects. Relationships are fetched when needed, rather than loading the entire database dependency graph at once. Each related local object can be expanded in turn, allowing you to follow a chain of relationships through the database.

The tree is a way to navigate relationships, rather than a hierarchy of ownership. The same object can appear in several places, and following relationships can lead back to an object you have already visited.

## Understanding the relationships

For each object, the browser combines two directions of dependency:

- **Outgoing dependencies:** objects referenced by the selected object, such as a table used by a view or a function called by a stored procedure.
- **Incoming dependencies:** objects that reference the selected object, such as views or procedures that use a table.

These relationships appear together in one list of related objects; they are not separated into incoming and outgoing groups. Repeated references to the same object, including references involving several columns, are consolidated into a single entry.

Foreign key relationships between tables are included in both directions. Expanding a table can therefore show tables it references through foreign keys as well as tables that reference it.

For example, if `SalesReport` reads from `OrderSummary`, and `OrderSummary` reads from `Orders`, expanding `OrderSummary` shows both `Orders` and `SalesReport`. Expanding either related object lets you continue exploring its own relationships.

Dependency information comes from SQL Server's `sys.sql_expression_dependencies` catalog view, supplemented by `sys.foreign_keys`. The application does not use the deprecated `sp_depends` procedure. Where a schema-qualified local reference can be resolved safely, it can also identify a target created after the referencing module.

## Inspecting object properties and SQL definitions

Select an object and open **Properties** to inspect:

- Its SQL Server object ID.
- Its object name and type.
- Its schema name and schema ID.
- Its related objects.
- Its SQL definition, when available.

Double-click an entry in the properties dialog's dependency list to open that object's properties in another dialog. This lets you inspect related objects while keeping the original object's details open.

SQL definitions are retrieved from SQL Server metadata. Tables show an explicit message that source is unavailable; the application does not generate table creation scripts. If a definition is encrypted, inaccessible, or otherwise unavailable, the application reports that condition rather than displaying an unexplained empty source field.

## External and unresolved references

References do not have to resolve to a local object to remain visible. The browser distinguishes these cases:

| Reference type | Meaning |
| --- | --- |
| `EXTERNAL_REFERENCE` | A recorded reference points to another database or a linked server. Its qualified name is preserved. |
| `UNRESOLVED_REFERENCE` | SQL Server records a reference, but the browser cannot safely resolve it to a local object. The target might be missing or depend on execution context. |
| `NON_OBJECT_REFERENCE` | The dependency refers to an entity outside the local object categories that the browser can navigate, such as a user-defined type. |

These entries are displayed as leaves in the tree. Opening their properties explains that their definitions and further dependencies cannot be inspected as local objects in the current connection.

## Connecting and refreshing

The connection dialog provides two ways to specify a connection. The selected tab determines which settings are used:

- **Connection properties:** enter a server and database, choose Windows authentication or SQL Server authentication, and optionally select **Trust server certificate**. The database dropdown retrieves available database names using the supplied connection settings.
- **Use a connection string:** supply a SQL Server connection string. Its settings, including authentication, encryption, and certificate options, take precedence over the fields on the other tab.

The dialog's test action and login action use the same connection settings and validation. They check the SQL Server version and access to the metadata needed for dependency browsing. The main window also provides a connection test and shows the connected server and database in its status area.

Use **Refresh** to reload the root object list after database changes. Expanding objects in the refreshed tree retrieves their current relationships.

## Error reporting

Connection failures, metadata query failures, insufficient permissions, unavailable definitions, and problems reading or saving connection settings are reported in dialogs with the underlying error message.

If loading the root object list fails, the application clears the incomplete list and updates its status message. If loading an object's dependencies fails, the expansion is cancelled and can be retried by expanding the same object again. Failed queries are not presented as successful searches with no dependencies.

## Compatibility and metadata access

The application targets Windows and .NET Framework 4.8, and supports SQL Server 2022 or later.

The database connection needs database-level `VIEW DEFINITION` permission and `SELECT` access to `sys.sql_expression_dependencies`. These checks help prevent restricted metadata visibility from being mistaken for an absence of relationships. Access to an individual definition may still be restricted or unavailable, and such failures are reported when the object is inspected.

## Scope and limitations

The browser shows relationships recorded in SQL Server metadata, with the following limits:

- It inspects one connected database at a time. Outgoing references to other databases or linked servers are shown when recorded in that database, but the application does not scan other databases for incoming references.
- SQL assembled dynamically at runtime is not tracked by the dependency catalog and may therefore be absent from the results.
- Unresolved or execution-context-dependent references cannot always be linked to a specific local object.
- The root folders cover the object categories listed above, rather than every entity supported by SQL Server.
- The display is at object level. It does not provide a column-level dependency diagram or a separate view of dependency direction.
- Browsing relationships does not execute modules, validate their business behavior, or prove that a proposed database change is safe.

The application is intended as an aid to understanding database structure and investigating related objects. Its results should be considered alongside the relevant SQL definitions and any application code that accesses the database.
