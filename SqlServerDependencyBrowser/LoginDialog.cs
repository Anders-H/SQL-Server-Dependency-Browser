using System;
using System.Data.SqlClient;
using System.Windows.Forms;

namespace SqlServerDependencyBrowser;

public partial class LoginDialog : Form
{
    public string ConnectionString { get; private set; }
    public string ServerName { get; private set; }
    public string DatabaseName { get; private set; }

    public LoginDialog()
    {
        InitializeComponent();
    }

    public DialogResult ShowDialog(IWin32Window owner, string connectionString)
    {
        ConnectionString = connectionString;
        return ShowDialog(owner);
    }

    private SqlConnectionStringBuilder BuildConnection(bool requireDatabase = true)
    {
        if (tabControl1.SelectedTab == tabPage2)
            return string.IsNullOrWhiteSpace(txtConStr.Text) ? throw new InvalidOperationException("Enter a connection string.") : new SqlConnectionStringBuilder(txtConStr.Text);

        if (string.IsNullOrWhiteSpace(txtServer.Text))
            throw new InvalidOperationException("Enter a server name.");
        
        if (requireDatabase && string.IsNullOrWhiteSpace(cboDatabase.Text))
            throw new InvalidOperationException("Enter a database name.");

        return new SqlConnectionStringBuilder(ConnectionString)
        {
            DataSource = txtServer.Text.Trim(),
            InitialCatalog = cboDatabase.Text.Trim(),
            IntegratedSecurity = radioIntegrated.Checked,
            UserID = radioIntegrated.Checked ? "" : txtUsername.Text,
            Password = radioIntegrated.Checked ? "" : txtPassword.Text,
            TrustServerCertificate = chkTrustServerCertificate.Checked
        };
    }

    private static void ValidateConnection(string connectionString)
    {
        if (!SqlHelper.CheckVersion(connectionString))
            throw new InvalidOperationException("SQL Server 2022 or later is required.");

        using var cn = new SqlConnection(connectionString);
        cn.Open();
        SqlHelper.EnsureMetadataAccess(cn);
    }

    private void btnTest_Click(object sender, EventArgs e)
    {
        Cursor = Cursors.WaitCursor;
        btnTest.Enabled = false;

        try
        {
            ValidateConnection(BuildConnection().ConnectionString);
            MessageBox.Show(this, @"Test successful.", @"Test completed", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, @"Could not test the connection.

" + ex.Message, @"Test failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            btnTest.Enabled = true;
            Cursor = Cursors.Default;
        }
    }

    private void radioIntegrated_CheckedChanged(object sender, EventArgs e) =>
        UpdateSecurityControls();

    private void radioSQLSecurity_CheckedChanged(object sender, EventArgs e) =>
        UpdateSecurityControls();

    private void UpdateSecurityControls()
    {
        lblUsername.Enabled = radioSQLSecurity.Checked;
        txtUsername.Enabled = radioSQLSecurity.Checked;
        lblPassword.Enabled = radioSQLSecurity.Checked;
        txtPassword.Enabled = radioSQLSecurity.Checked;
    }

    private void btnOK_Click(object sender, EventArgs e)
    {
        Cursor = Cursors.WaitCursor;
        btnOK.Enabled = false;
        try
        {
            var builder = BuildConnection();
            ValidateConnection(builder.ConnectionString);
            ConnectionString = builder.ConnectionString;
            ServerName = builder.DataSource;
            using (var cn = new SqlConnection(ConnectionString))
            {
                cn.Open();
                DatabaseName = cn.Database;
            }
            SaveForm();
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not connect or save the connection settings.\n\n" + ex.Message, "Login failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            btnOK.Enabled = true;
            Cursor = Cursors.Default;
        }
    }

    private void SaveForm()
    {
        var securityType = "";

        if (radioIntegrated.Checked)
            securityType = "Integrated";
        else if (radioSQLSecurity.Checked)
            securityType = "SQL";

        if (Application.UserAppDataRegistry == null)
        {

        }
        else
        {
            Application.UserAppDataRegistry.SetValue("ServerName", txtServer.Text);
            Application.UserAppDataRegistry.SetValue("SecurityType", securityType);
            Application.UserAppDataRegistry.SetValue("Database", cboDatabase.Text);
            Application.UserAppDataRegistry.SetValue("Username", txtUsername.Text);
            Application.UserAppDataRegistry.SetValue("RememberPass", chkRememberPassword.Checked ? "Yes" : "No");
            Application.UserAppDataRegistry.SetValue("Pass", chkRememberPassword.Checked ? txtPassword.Text : "");
            Application.UserAppDataRegistry.SetValue("DesieredConnectionString", txtConStr.Text);
            Application.UserAppDataRegistry.SetValue("TrustServerCertificate", chkTrustServerCertificate.Checked ? "Yes" : "No");
        }
    }

    private void LoginDialog_Load(object sender, EventArgs e)
    {
        try
        {
            if (Application.UserAppDataRegistry == null)
                return;

            txtServer.Text = Application.UserAppDataRegistry.GetValue("ServerName", "") as string ?? "";
            var securityType = Application.UserAppDataRegistry.GetValue("SecurityType", "") as string ?? "";

            switch (securityType)
            {
                case "Integrated":
                    radioIntegrated.Checked = true;
                    break;
                case "SQL":
                    radioSQLSecurity.Checked = true;
                    break;
            }

            cboDatabase.Text = Application.UserAppDataRegistry.GetValue("Database", "") as string ?? "";
            txtUsername.Text = Application.UserAppDataRegistry.GetValue("Username", "") as string ?? "";
            chkRememberPassword.Checked = (Application.UserAppDataRegistry.GetValue("RememberPass", "") as string ?? "") == "Yes";
            txtPassword.Text = Application.UserAppDataRegistry.GetValue("Pass", "") as string ?? "";
            txtConStr.Text = Application.UserAppDataRegistry.GetValue("DesieredConnectionString", "") as string ?? "";
            chkTrustServerCertificate.Checked = (Application.UserAppDataRegistry.GetValue("TrustServerCertificate", "") as string ?? "") == "Yes";

        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not load connection settings.\n\n" + ex.Message, "Settings failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void cboDatabase_DropDown(object sender, EventArgs e)
    {
        cboDatabase.Items.Clear();
        Cursor = Cursors.WaitCursor;
        try
        {
            var builder = BuildConnection(false);
            builder.InitialCatalog = "master";
            using var cn = new SqlConnection(builder.ConnectionString);
            cn.Open();
            using var cmd = new SqlCommand("SELECT name FROM sys.databases WHERE name <> 'master' ORDER BY name", cn);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                cboDatabase.Items.Add(reader.GetString(0));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not load the database list.\n\n" + ex.Message, "Database list failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }
}
