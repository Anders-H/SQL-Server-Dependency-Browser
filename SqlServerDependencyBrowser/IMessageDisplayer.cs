using System.Windows.Forms;

namespace SqlServerDependencyBrowser;

public interface IMessageDisplayer
{
    void Void(IWin32Window owner, string text, string title);
    void Fail(IWin32Window owner, string text, string title);
    void Tell(IWin32Window owner, string text, string title);
}
