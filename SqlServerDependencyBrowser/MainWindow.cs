using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SqlServerDependencyBrowser;

public partial class MainWindow : Form
{
    private string _connectionString = "";
    private string _serverName = "";
    private string _databaseName = "";
    private IMessageDisplayer Md { get; } = new MessageDisplayer();
    private MainWindowController _c;
    private CancellationTokenSource _propertiesCancellation;
    private Task _propertiesTask = Task.CompletedTask;
    private readonly Func<string, DbObject, CancellationToken, Task<ObjectMetadata>> _metadataLoader = ObjectMetadataReader.LoadAsync;

    public MainWindow()
    {
        InitializeComponent();
        ClientSize = new System.Drawing.Size(1100, 700);
        MinimumSize = new System.Drawing.Size(850, 500);
        splitContainer1.SplitterDistance = 300;
        lvProperties.FullRowSelect = true;
        lvProperties.ShowItemToolTips = true;
        lvProperties.Columns[0].Width = 300;
        lvProperties.DoubleClick += lvProperties_DoubleClick;
        lvProperties.KeyDown += lvProperties_KeyDown;
        Disposed += (sender, args) => CancelPropertyLoad();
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
        _propertiesTask = LoadSelectedPropertiesAsync(null);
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

    private void treeView1_AfterSelect(object sender, TreeViewEventArgs e)
    {
        var obj = e.Node?.Tag as DbObject;
        btnProperties.Enabled = obj != null;
        _propertiesTask = LoadSelectedPropertiesAsync(obj);
    }

    private void CancelPropertyLoad()
    {
        _propertiesCancellation?.Cancel();
        _propertiesCancellation = null;
    }

    private async Task LoadSelectedPropertiesAsync(DbObject obj)
    {
        CancelPropertyLoad();
        if (IsDisposed || Disposing)
            return;
        ShowMetadata(new ObjectMetadata());
        if (obj == null)
            return;

        var initial = new ObjectMetadata();
        initial.Add("Selection", "Name", obj.Name);
        initial.Add("Selection", "Object ID", obj.Id.ToString());
        initial.Add("Selection", "Type", obj.Type);
        if (obj.Id == 0)
        {
            initial.Add("Selection", "Status", "This reference is external, unresolved, or a non-object entity. Further metadata cannot be read as a local object in the current database.");
            ShowMetadata(initial);
            return;
        }
        initial.Add("Selection", "Status", "Loading object properties...");
        ShowMetadata(initial);

        var request = new CancellationTokenSource();
        _propertiesCancellation = request;
        bool IsCurrent() => _propertiesCancellation == request && !request.IsCancellationRequested && !IsDisposed && !Disposing;
        try
        {
            var metadata = await _metadataLoader(_connectionString, obj, request.Token);
            if (!IsCurrent())
                return;
            ShowMetadata(metadata);
            if (metadata.Errors.Count != 0)
                Md.Fail(this, $"Some properties for {obj.Name} could not be loaded. Available properties are still displayed.\n\n"
                    + string.Join("\n\n", metadata.Errors), "Object properties incomplete");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // Changing the selection, refreshing, or closing the window cancels an obsolete request.
        }
        catch (Exception ex)
        {
            if (!IsCurrent())
                return;
            initial.Properties.RemoveAll(property => property.Name == "Status");
            initial.Add("Selection", "Error", ex.Message);
            ShowMetadata(initial);
            Md.Fail(this, $"Could not load properties for {obj.Name}.\n\n" + ex.Message, "Object properties failed");
        }
        finally
        {
            if (_propertiesCancellation == request)
                _propertiesCancellation = null;
            request.Dispose();
        }
    }

    private void ShowMetadata(ObjectMetadata metadata)
    {
        lvProperties.BeginUpdate();
        try
        {
            lvProperties.Items.Clear();
            lvProperties.Groups.Clear();
            var groups = new Dictionary<string, ListViewGroup>();
            foreach (var property in metadata.Properties)
            {
                if (!groups.TryGetValue(property.Section, out var group))
                {
                    group = new ListViewGroup(property.Section, HorizontalAlignment.Left);
                    groups.Add(property.Section, group);
                    lvProperties.Groups.Add(group);
                }
                var value = property.Value ?? "";
                var item = new ListViewItem(property.Name, group) { Tag = property };
                // The complete value is retained in Tag and can be opened or copied without truncation.
                item.SubItems.Add(value.Replace("\r", "").Replace("\n", " ").Replace("\t", "    "));
                item.ToolTipText = property.Name + "\n" + (value.Length > 1000 ? value.Substring(0, 1000) + "..." : value)
                    + "\nDouble-click or press Enter to view the full value. Ctrl+C copies the value.";
                lvProperties.Items.Add(item);
            }
        }
        finally
        {
            lvProperties.EndUpdate();
        }
    }

    private void lvProperties_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Control && e.KeyCode == Keys.C)
        {
            e.SuppressKeyPress = true;
            if (lvProperties.SelectedItems.Count == 0 || lvProperties.SelectedItems[0].Tag is not MetadataProperty property)
                return;
            try
            {
                Clipboard.SetText(string.IsNullOrEmpty(property.Value) ? "(empty)" : property.Value);
            }
            catch (Exception ex)
            {
                Md.Fail(this, "Could not copy the property value.\n\n" + ex.Message, "Copy failed");
            }
        }
        else if (e.KeyCode == Keys.Enter)
        {
            e.SuppressKeyPress = true;
            lvProperties_DoubleClick(sender, EventArgs.Empty);
        }
    }

    private void lvProperties_DoubleClick(object sender, EventArgs e)
    {
        if (lvProperties.SelectedItems.Count == 0 || lvProperties.SelectedItems[0].Tag is not MetadataProperty property)
            return;
        using var dialog = new Form
        {
            Text = property.Section + " - " + property.Name,
            StartPosition = FormStartPosition.CenterParent,
            Size = new System.Drawing.Size(850, 600),
            MinimizeBox = false,
            ShowInTaskbar = false
        };
        using var font = new System.Drawing.Font(System.Drawing.FontFamily.GenericMonospace, 10);
        using var value = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Text = property.Value ?? "",
            Font = font
        };
        dialog.Controls.Add(value);
        dialog.ShowDialog(this);
    }

    private void btnProperties_Click(object sender, EventArgs e)
    {
        if (treeView1.SelectedNode?.Tag is not DbObject obj)
            return;
        using var dialog = new PropertiesDialog();
        dialog.ShowDialog(this, obj, _connectionString);
    }
}
