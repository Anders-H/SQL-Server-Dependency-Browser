using System;
using System.Windows.Forms;

namespace SqlServerDependencyBrowser;

public partial class PropertiesDialog : Form
{
    private DbObject DbObject { get; set; }
    private string ConnectionString { get; set; }
    private bool MoveAway { get; set; }

    public PropertiesDialog()
    {
        InitializeComponent();
    }

    internal DialogResult ShowDialog(IWin32Window owner, DbObject d, string connectionString, bool moveAway = false)
    {
        DbObject = d;
        ConnectionString = connectionString;
        MoveAway = moveAway;
        return ShowDialog(owner);
    }

    private void PropertiesDialog_Shown(object sender, EventArgs e)
    {
        txtObjectID.Text = DbObject.Id.ToString();
        txtType.Text = DbObject.Type;
        txtName.Text = DbObject.Name;
        listBox1.Items.Clear();
        if (DbObject.Id == 0)
        {
            txtSource.Text = "This reference is external or cannot be resolved in the current database. Its definition and dependencies cannot be opened here.";
            return;
        }
        Refresh();
        Cursor = Cursors.WaitCursor;

        try
        {
            using (var cn = new System.Data.SqlClient.SqlConnection(ConnectionString))
            {
                cn.Open();
                var sys = SysObject.GetObject(cn, DbObject.Id, DbObject.Type);
                txtName.Text = sys.Name;

                if (sys.SchemaId > 0 && !string.IsNullOrEmpty(sys.SchemaName))
                    txtSchema.Text = $@"{sys.SchemaName} (ID {sys.SchemaId})";
                else if (sys.SchemaId > 0)
                    txtSchema.Text = $@"ID {sys.SchemaId}";
                else if (!(string.IsNullOrEmpty(sys.SchemaName)))
                    txtSchema.Text = sys.SchemaName;

                var deps = sys.GetDependencies(cn);

                foreach (var o in deps)
                    listBox1.Items.Add(o);

                txtSource.Text = sys.GetSource(cn);
                cn.Close();
            }
        }
        catch (Exception ex)
        {
            txtSource.Text = "Object details could not be fully loaded.";
            MessageBox.Show(this, "Could not load object details.\n\n" + ex.Message, "Properties failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }

    private void PropertiesDialog_Load(object sender, EventArgs e)
    {
        if (!MoveAway)
            return;

        Top += 10;
        Left += 10;
    }

    private void listBox1_MouseDoubleClick(object sender, MouseEventArgs e)
    {
        var index = listBox1.IndexFromPoint(e.X, e.Y);

        if (index == ListBox.NoMatches)
            return;

        if (index < 0 || index >= listBox1.Items.Count)
            return;

        if (!(listBox1.Items[index] is DbObject item))
            return;

        using (var x = new PropertiesDialog())
            x.ShowDialog(this, item, ConnectionString, true);
    }
}