using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Windows.Forms;

namespace SqlServerDependencyBrowser;

public partial class MainWindow : Form
{
    private string _connectionString = "";
    private string _serverName = "";
    private string _databaseName = "";
    private IMessageDisplayer Md { get; } = new MessageDisplayer();
    private MainWindowController _c;

    public MainWindow()
    {
        InitializeComponent();
    }

    private void Form1_Load(object sender, EventArgs e)
    {
        _c = new MainWindowController(treeView1);
        lblStatus.Text = @"Not connected.";
    }

    private void Form1_Shown(object sender, EventArgs e)
    {
        Refresh();
        Connect();
    }

    private void btnConnect_Click(object sender, EventArgs e) => Connect();

    private void Connect()
    {
        using var dialog = new LoginDialog();
        if (dialog.ShowDialog(this, _connectionString) != DialogResult.OK)
            return;
        _serverName = dialog.ServerName;
        _databaseName = dialog.DatabaseName;
        _connectionString = dialog.ConnectionString;
        LoadRoot();
    }

    private void btnTest_Click(object sender, EventArgs e)
    {
        Cursor = Cursors.WaitCursor;
        try
        {
            if (!SqlHelper.CheckVersion(_connectionString))
                throw new InvalidOperationException("SQL Server 2022 or later is required.");

            using var cn = new SqlConnection(_connectionString);
            cn.Open();
            SqlHelper.EnsureMetadataAccess(cn);
            Md.Void(this, "Test successful.", "Test completed");
        }
        catch (Exception ex)
        {
            lblStatus.Text = "Connection test failed.";
            Md.Fail(this, "Could not test the connection.\n\n" + ex.Message, "Test failed");
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }

    private void btnRefresh_Click(object sender, EventArgs e) => LoadRoot();

    private static int ObjectIcon(string type) =>
        type == "USER_TABLE" ? 2 : type == "VIEW" ? 3 : type == "SQL_STORED_PROCEDURE" ? 4 : 1;

    private static void AddObjectNode(TreeNode parent, DbObject obj)
    {
        var node = parent.Nodes.Add(obj.Id == 0 ? obj.ToString() : obj.Name);
        node.Tag = obj;
        node.ImageIndex = ObjectIcon(obj.Type);
        node.SelectedImageIndex = node.ImageIndex;
        if (obj.Id != 0)
            node.Nodes.Add("Dummy");
    }

    private void LoadRoot()
    {
        treeView1.Nodes.Clear();
        btnProperties.Enabled = false;
        Cursor = Cursors.WaitCursor;

        try
        {
            var constraints = _c.AddRootFolder("Check Constraints", 0);
            var scalar = _c.AddRootFolder("Functions - Scalar", 0);
            var procedures = _c.AddRootFolder("Stored Procedures", 0);
            var tableFunctions = _c.AddRootFolder("Functions - Table Valued", 0);
            var tables = _c.AddRootFolder("Tables", 0);
            var triggers = _c.AddRootFolder("Triggers", 0);
            var views = _c.AddRootFolder("Views", 0);
            var folders = new Dictionary<string, TreeNode>
            {
                ["CHECK_CONSTRAINT"] = constraints,
                ["SQL_SCALAR_FUNCTION"] = scalar,
                ["SQL_STORED_PROCEDURE"] = procedures,
                ["SQL_TABLE_VALUED_FUNCTION"] = tableFunctions,
                ["SQL_INLINE_TABLE_VALUED_FUNCTION"] = tableFunctions,
                ["USER_TABLE"] = tables,
                ["SQL_TRIGGER"] = triggers,
                ["VIEW"] = views
            };
            using var cn = new SqlConnection(_connectionString);
            cn.Open();
            SqlHelper.EnsureMetadataAccess(cn);
            using var cmd = new SqlCommand(@"
SELECT object_id, QUOTENAME(SCHEMA_NAME(schema_id)) + '.' + QUOTENAME(name), type_desc
FROM sys.objects WHERE is_ms_shipped = 0 ORDER BY 2", cn);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var type = reader.GetString(2);
                if (folders.TryGetValue(type, out var folder))
                    AddObjectNode(folder, new DbObject(reader.GetInt32(0), reader.GetString(1), type));
            }
            lblStatus.Text = $"Connected to server {_serverName}, database {_databaseName}.";
        }
        catch (Exception ex)
        {
            treeView1.Nodes.Clear();
            lblStatus.Text = "Could not load database objects. Use Refresh to try again.";
            Md.Fail(this, "Could not load database objects.\n\n" + ex.Message, "Load failed");
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }

    private void treeView1_BeforeExpand(object sender, TreeViewCancelEventArgs e)
    {
        if (e.Node.Nodes.Count == 1 && e.Node.Nodes[0].Tag == null && e.Node.Nodes[0].Text == "Dummy")
            e.Cancel = !PopulateChildren(e.Node);
    }

    private bool PopulateChildren(TreeNode parent)
    {
        if (parent.Tag is not DbObject obj || obj.Id == 0)
            return true;
        Cursor = Cursors.WaitCursor;
        try
        {
            using var cn = new SqlConnection(_connectionString);
            cn.Open();
            var dependencies = SysObject.GetObject(cn, obj.Id, obj.Type).GetDependencies(cn);
            parent.Nodes.Clear();
            foreach (var dep in dependencies)
                AddObjectNode(parent, dep);
            return true;
        }
        catch (Exception ex)
        {
            // Retain a placeholder so expanding the node can retry after a transient error.
            parent.Nodes.Clear();
            parent.Nodes.Add("Dummy");
            Md.Fail(this, $"Could not load dependencies for {obj.Name}.\n\n" + ex.Message, "Dependencies failed");
            return false;
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }

    private void btnAbout_Click(object sender, EventArgs e) =>
        Md.Tell(this, $"SQL Server Dependency Browser version {Application.ProductVersion} for SQL Server 2022 or later.", "About");

    private void treeView1_AfterSelect(object sender, TreeViewEventArgs e) =>
        btnProperties.Enabled = e.Node?.Tag is DbObject;

    private void btnProperties_Click(object sender, EventArgs e)
    {
        if (treeView1.SelectedNode?.Tag is not DbObject obj)
            return;
        using var dialog = new PropertiesDialog();
        dialog.ShowDialog(this, obj, _connectionString);
    }
}
