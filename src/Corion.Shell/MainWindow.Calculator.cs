using System.Windows;

namespace Corion.Shell;

public partial class MainWindow
{
    private CalculatorWindow? calculatorWindow;
    private bool calculatorPrivateContext;
    private void ShowCalculator(object sender,RoutedEventArgs e) => OpenCalculator();
    internal void OpenCalculator()
    {
        if(closed || clearingBrowsingData) return; CloseAllPopups();
        var privateContext=IsPrivateWindow || activeTab?.IsPrivate==true;
        if(calculatorWindow is not null && privateContext!=calculatorPrivateContext) { calculatorWindow.Close(); calculatorWindow=null; }
        if(calculatorWindow is null)
        {
            calculatorPrivateContext=privateContext;
            calculatorWindow=new CalculatorWindow(this); calculatorWindow.Closed+=(_,_)=>calculatorWindow=null; calculatorWindow.Show();
        }
        else { if(calculatorWindow.WindowState==WindowState.Minimized) calculatorWindow.WindowState=WindowState.Normal; calculatorWindow.Activate(); }
    }
}
