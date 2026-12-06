using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Corion.Shell;

internal sealed class CalculatorWindow : EverydayToolWindow
{
    private readonly TextBox expression;
    private readonly TextBox result;
    private readonly TextBlock status;
    private readonly WrapPanel science;
    private readonly ListBox history;
    private readonly ObservableCollection<string> entries = [];
    private bool degrees = true;
    private bool justEvaluated;
    // Calculator-sized (1 Dec 2026): 610×820 opened taller than a 1080p screen at 125% and much wider than the
    // keypad needs. History scrolls with the window when it runs out of room.
    internal CalculatorWindow(Window? owner) : base(owner,"Calculator",400,780)
    {
        MinWidth = 360; MinHeight = 480;
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var content = new StackPanel(); scroll.Content = content; Body.Children.Add(scroll);
        content.Children.Add(Label("Calculator",true));
        var modes = new WrapPanel();
        var standard = Named(new RadioButton { Content = "Standard", IsChecked = true, GroupName = "CalculatorMode" },"CalculatorStandard");
        var scientific = Named(new RadioButton { Content = "Scientific", GroupName = "CalculatorMode" },"CalculatorScientific");
        modes.Children.Add(standard); modes.Children.Add(scientific);
        var angle = ActionButton("DEG",ToggleAngle);
        Named(angle,"CalculatorAngle"); angle.ToolTip = "Switch degrees / radians"; angle.VerticalAlignment = standard.VerticalAlignment = scientific.VerticalAlignment = VerticalAlignment.Center; angle.Margin = standard.Margin = scientific.Margin = new Thickness(0,4,14,8); modes.Children.Add(angle); content.Children.Add(modes);
        expression = Named(Input("Calculator expression",1024),"CalculatorExpression"); expression.FontSize = 20; expression.MinHeight = 55;
        expression.TextWrapping = TextWrapping.Wrap; content.Children.Add(expression);
        expression.TextChanged += (_,_)=>justEvaluated=false;
        expression.PreviewTextInput += (_,e)=>{if(justEvaluated){if(expression.SelectionLength==0&&expression.CaretIndex==expression.Text.Length)PrepareAfterResult(e.Text);else justEvaluated=false;}};
        expression.PreviewMouseDown += (_,_)=>justEvaluated=false;
        result = Named(Input("Calculation result",128),"CalculatorResult"); result.IsReadOnly = true; result.FontSize = 32; result.FontWeight = FontWeights.SemiBold;
        result.Text = "0"; result.BorderThickness = new Thickness(0); result.Background = Brushes.Transparent; result.TextAlignment = TextAlignment.Right;
        // A long result such as 1.7453292519057E-05 is scaled down to fit; cut off, its exponent reads as another number.
        var fit = new Viewbox { Child = result, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(new Grid { MinHeight = 74, Children = { fit } }); // fixed row, so the keys stay put when the text shrinks
        status = Named(Label("Enter an expression, then press Enter. Use . for decimals."),"CalculatorStatus"); status.MinHeight = 24; content.Children.Add(status);
        science = Named(new WrapPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0,0,0,7) },"CalculatorScientificKeys");
        foreach (var token in new[] { "sin(","cos(","tan(","asin(","acos(","atan(","ln(","log(","exp(","abs(","root(","^","!","pi","e","(",")","," })
        { var key = ActionButton(token.Length>1?token.TrimEnd('('):token,()=>Insert(token)); key.MinWidth = 58; if(token=="root(") key.ToolTip="root(value, degree), for example root(27,3)"; science.Children.Add(key); }
        // Scientific keys add four rows: grow the window by that much (never past the screen) so = stays in view,
        // and give the height back when Standard is picked again. A maximized window is left alone.
        double scientificExtra = 0;
        scientific.Checked += (_,_)=>
        {
            science.Visibility = Visibility.Visible;
            if (WindowState != WindowState.Normal) return;
            var grown = Math.Min(ActualHeight + 190, SystemParameters.WorkArea.Height);
            scientificExtra = Math.Max(0, grown - ActualHeight); Height = grown;
            if (Top + Height > SystemParameters.WorkArea.Bottom) Top = Math.Max(SystemParameters.WorkArea.Top, SystemParameters.WorkArea.Bottom - Height);
        };
        standard.Checked += (_,_)=>
        {
            science.Visibility = Visibility.Collapsed;
            if (WindowState == WindowState.Normal && scientificExtra > 0) Height = Math.Max(MinHeight, ActualHeight - scientificExtra);
            scientificExtra = 0;
        };
        content.Children.Add(science);
        var keys = new UniformGrid { Columns = 4 };
        foreach (var key in new[] { "%","CE","C","⌫","1/x","x²","√","÷","7","8","9","×","4","5","6","−","1","2","3","+","±","0",".","=" })
        {
            var token = key;
            var button = ActionButton(key,()=>Press(token)); button.Height = 40; button.FontSize = 18;
            if (key == "=") { Named(button,"CalculatorEquals"); button.Tag = "primary"; }
            keys.Children.Add(button);
        }
        content.Children.Add(keys);
        var historyActions = new WrapPanel { Margin = new Thickness(0,8,0,0) };
        historyActions.Children.Add(Named(ActionButton("Copy result",Copy),"CalculatorCopy")); historyActions.Children.Add(Named(ActionButton("Clear history",()=>entries.Clear()),"CalculatorClearHistory")); content.Children.Add(historyActions);
        content.Children.Add(Label("History · this window only · double-click to reuse"));
        history = Named(new ListBox { ItemsSource = entries, MinHeight = 60, MaxHeight = 130 },"CalculatorHistory");
        history.MouseDoubleClick += (_,_)=> { if (history.SelectedItem is string entry) { expression.Text = entry[..entry.LastIndexOf(" = ",StringComparison.Ordinal)]; expression.CaretIndex = expression.Text.Length; expression.Focus(); } };
        content.Children.Add(history);
        PreviewKeyDown += (_,e)=>
        {
            if(expression.IsKeyboardFocusWithin && e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.Back or Key.Delete)justEvaluated=false;
            if (e.Key == Key.Enter) { Evaluate(); e.Handled = true; }
            else if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.Control) { expression.Clear(); result.Text="0"; e.Handled=true; }
        };
        Loaded += (_,_)=>expression.Focus();
    }
    private void Press(string token)
    {
        if(token is "1/x" or "x²" or "√" or "±")PrepareAfterResult("+");
        if(token is "C" or "CE" or "⌫")justEvaluated=false;
        switch (token)
        {
            case "=": Evaluate(); break;
            case "C": expression.Clear(); result.Text="0"; status.Text="Cleared."; break;
            case "CE": expression.Text=Regex.Replace(expression.Text,@"(?:[\d.]+(?:[eE][+\-]?\d+)?|[A-Za-zπ]+)\s*[%!]?\s*$",""); expression.CaretIndex=expression.Text.Length; break;
            case "⌫": if(expression.SelectionLength>0) expression.SelectedText=""; else if(expression.CaretIndex>0) { var index=expression.CaretIndex; expression.Text=expression.Text.Remove(index-1,1); expression.CaretIndex=index-1; } break;
            case "1/x": Wrap("1/(",")"); break;
            case "x²": Wrap("(",")^2"); break;
            case "√": if(expression.Text.Length==0) Insert("sqrt("); else Wrap("sqrt(",")"); break;
            case "±": Wrap("-(",")"); break;
            default: Insert(token); break;
        }
        expression.Focus();
    }
    private void Wrap(string prefix,string suffix) { expression.Text=prefix+(expression.Text.Length==0?"0":expression.Text)+suffix; expression.CaretIndex=expression.Text.Length; }
    private void PrepareAfterResult(string token)
    {
        if(!justEvaluated)return;
        justEvaluated=false;
        expression.Text=token.Length==1&&"+\u2212-\u00D7*\u00F7/^!%".Contains(token,StringComparison.Ordinal)?"("+result.Text+")":"";
        expression.CaretIndex=expression.Text.Length;
    }
    private void Insert(string token)
    {
        PrepareAfterResult(token);
        if (expression.Text.Length-expression.SelectionLength+token.Length>1024) return;
        var caret=expression.SelectionStart; expression.SelectedText=token; expression.CaretIndex=caret+token.Length; expression.Focus();
    }
    private void Evaluate()
    {
        if (!CalculatorEngine.TryCalculate(expression.Text,degrees,out var value,out var error)) { result.Text=""; justEvaluated=false; status.Text=error; status.Foreground=Brushes.Salmon; return; } // QA COR-030: no stale result
        result.Text=CalculatorEngine.Format(value); justEvaluated=true; status.Text=degrees?"Result · DEG":"Result · RAD"; status.Foreground=Muted;
        var entry=expression.Text.Trim()+" = "+result.Text;
        if(entries.Count==0 || entries[0]!=entry) entries.Insert(0,entry); while(entries.Count>50) entries.RemoveAt(entries.Count-1);
    }
    private void Copy()
    {
        try { Clipboard.SetText(result.Text); status.Text="Result copied."; }
        catch (ExternalException) { status.Text="The clipboard is busy. Select the result and try again."; }
    }
    private void ToggleAngle()
    {
        degrees=!degrees; ((Button)FindName("CalculatorAngle")).Content=degrees?"DEG":"RAD";
        status.Text=degrees?"Trigonometry uses degrees.":"Trigonometry uses radians.";
    }
}
