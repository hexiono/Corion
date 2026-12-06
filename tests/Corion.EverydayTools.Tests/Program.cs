using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Corion.Shell;

internal static class Program
{
    private static int assertions;
    private static void Check(bool condition, string message) { assertions++; if (!condition) throw new Exception(message); }
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Directory.CreateDirectory(ProfilePaths.DataDirectory);
            void Calc(string expression, double expected, bool degrees = true)
            {
                Check(CalculatorEngine.TryCalculate(expression, degrees, out var result, out _), expression + " parses");
                Check(Math.Abs(result - expected) <= Math.Max(1e-10, Math.Abs(expected) * 1e-10), expression + " result");
            }
            Calc("2+3*4", 14); Calc("(2+3)*4", 20); Calc("20% of 80", 16); Calc("2^3^2", 512);
            Calc("-2^2", -4); Calc("2^-3", .125); Calc("sin(30)", .5); Calc("cos(pi)", -1, false);
            Calc("sqrt(81)+log(100)+ln(e)", 12); Calc("5!",120); Calc("root(27,3)",3); Calc("1e3+2.5",1002.5);
            Calc("2×3−4÷2",4); Calc("abs(-3)+exp(0)",4);
            foreach (var zero in new[] { "sin(180)", "sin(3600)", "cos(90)", "cos(270)", "tan(180)" })
                Check(CalculatorEngine.TryCalculate(zero,true,out var noise,out _) && CalculatorEngine.Format(noise)=="0", zero + " is 0");
            foreach (var invalid in new[] { "1/0", "sqrt(-1)", "log(0)", "2^9999", "1e999", "foo(2)", "1+", "root(2,0)", "171!", new string('(',40)+"1"+new string(')',40) })
                Check(!CalculatorEngine.TryCalculate(invalid,true,out _,out var error) && error.Length>0, "Reject " + invalid);
            var now = DateTimeOffset.Parse("2026-10-15T12:00:00Z");
            var store = new ReminderStore();
            var todo = store.Save(null,"Buy milk","",null,now);
            var task = store.Save(null,"Meeting","Bring notes",now.AddMinutes(1),now);
            var scheduler = new ReminderScheduler(store, () => now);
            var alerts = new List<ReminderItem>(); scheduler.Due += items => alerts.AddRange(items);
            scheduler.Tick(); Check(alerts.Count==0,"No early alert");
            now=now.AddMinutes(1); scheduler.Tick(); scheduler.Tick(); Check(alerts.Count==1,"One due alert");
            var reload = new ReminderStore(); var afterRestart = new ReminderScheduler(reload,()=>now);
            var repeated=0; afterRestart.Due += items=>repeated+=items.Count; afterRestart.Tick(); Check(repeated==0,"No repeated alert after restart");
            reload.Snooze(task.Id,now.AddMinutes(10)); now=now.AddMinutes(10); afterRestart.Tick(); Check(repeated==1,"Snooze alerts once");
            reload.SetCompleted(task.Id,true); Check(reload.List().Single(x=>x.Id==task.Id).Completed,"Completion persists");
            reload.Delete(todo.Id); Check(new ReminderStore().List().Count==1,"Deletion persists");
            var missed=reload.Save(null,"Missed","",now.AddDays(-1),now); afterRestart.Tick(); afterRestart.Tick(); Check(repeated==2,"Missed reminder catches up once");
            var edited=reload.Save(missed.Id,"Edited","",now.AddMinutes(5),now.AddTicks(1),missed.ModifiedUtc);
            try { reload.Save(missed.Id,"Stale edit","",now,now,missed.ModifiedUtc); throw new Exception("Stale edit accepted"); }
            catch(InvalidOperationException) { Check(reload.List().Single(x=>x.Id==missed.Id).Title=="Edited","Stale multi-window edit rejected"); }
            afterRestart.Tick(); Check(repeated==2,"Rescheduled reminder is not early");
            now=now.AddMinutes(5); afterRestart.Tick(); Check(repeated==3,"Rescheduled reminder alerts at new time");
            var otherScheduler=new ReminderScheduler(reload,()=>now); var duplicateAlerts=0; otherScheduler.Due+=items=>duplicateAlerts+=items.Count;
            otherScheduler.Tick(); Check(duplicateAlerts==0,"A second window scheduler cannot claim an alerted reminder twice"); otherScheduler.Dispose();
            var emptyTitle=false; try { reload.Save(null," ","",null,now); } catch(ArgumentException) { emptyTitle=true; } Check(emptyTitle,"Blank title rejected");
            var longTitle=false; try { reload.Save(null,new string('x',161),"",null,now); } catch(ArgumentException) { longTitle=true; } Check(longTitle,"Title bounded");
            var original=File.ReadAllBytes(ProfilePaths.FilePath("reminders.json"));
            File.WriteAllText(ProfilePaths.FilePath("reminders.json"),"broken");
            try { new ReminderStore().Save(null,"Never overwrite","",null,now); throw new Exception("Corrupt save accepted"); }
            catch (InvalidDataException) { Check(File.ReadAllText(ProfilePaths.FilePath("reminders.json"))=="broken","Corrupt data preserved"); }
            File.WriteAllBytes(ProfilePaths.FilePath("reminders.json"),original);
            var document=System.Text.Json.Nodes.JsonNode.Parse(original)!;
            document["items"]!.AsArray().Add(document["items"]![0]!.DeepClone());
            File.WriteAllText(ProfilePaths.FilePath("reminders.json"),document.ToJsonString());
            var duplicatesRejected=false; try { new ReminderStore().List(); } catch(InvalidDataException) { duplicatesRejected=true; }
            Check(duplicatesRejected,"Duplicate persisted IDs are rejected"); File.WriteAllBytes(ProfilePaths.FilePath("reminders.json"),original);
            scheduler.Dispose(); afterRestart.Dispose();
            var stopped=reload.Save(null,"Disposed scheduler","",now,now); afterRestart.Tick(); Check(repeated==3,"Disposed scheduler stops callbacks"); reload.Delete(stopped.Id);
            var app = new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            var calculator = new CalculatorWindow(null); Show(calculator);
            var expression=(TextBox)calculator.FindName("CalculatorExpression"); expression.Text="sin(30)+2^3";
            ((Button)calculator.FindName("CalculatorEquals")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(((TextBox)calculator.FindName("CalculatorResult")).Text=="8.5","Calculator native controls calculate");
            Check(((ListBox)calculator.FindName("CalculatorHistory")).Items.Count==1,"Native calculation history records result");
            var screenshotRoot=args.Length>0?args[0]:Path.Combine(ProfilePaths.DataDirectory,"screenshots"); Directory.CreateDirectory(screenshotRoot);
            IEnumerable<System.Windows.DependencyObject> Nodes(System.Windows.DependencyObject node){yield return node;for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)foreach(var child in Nodes(System.Windows.Media.VisualTreeHelper.GetChild(node,i)))yield return child;}
            void Key(string text)=>Nodes(calculator).OfType<Button>().First(b=>b.Content is string value&&value==text).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            expression.Text="2+3";Key("=");Key("\u00D7");Key("2");Key("=");
            Check(((TextBox)calculator.FindName("CalculatorResult")).Text=="10","Standard keypad operators continue from the displayed result");
            expression.Text="2+3";Key("=");Key("4");Key("=");
            Check(((TextBox)calculator.FindName("CalculatorResult")).Text=="4","Standard keypad digits start a fresh calculation after equals");
            expression.Text="2+3";Key("=");Key("x\u00B2");Key("=");
            Check(((TextBox)calculator.FindName("CalculatorResult")).Text=="25","Standard unary keys operate on the displayed result");
            ((RadioButton)calculator.FindName("CalculatorScientific")).IsChecked=true;calculator.UpdateLayout();
            expression.Text="2-5";Key("=");Key("^");Key("2");Key("=");
            Check(((TextBox)calculator.FindName("CalculatorResult")).Text=="9","Operator continuation preserves a negative result as one operand");
            expression.Text="2-5";Key("=");Key("!");Key("=");
            Check(((TextBlock)calculator.FindName("CalculatorStatus")).Text.Contains("Factorial",StringComparison.OrdinalIgnoreCase),"Continued factorial rejects a displayed negative result");
            ((RadioButton)calculator.FindName("CalculatorStandard")).IsChecked=true;expression.Text="125 / 5";Key("=");
            Capture(calculator,Path.Combine(screenshotRoot,"calculator.png"));
            ((RadioButton)calculator.FindName("CalculatorScientific")).IsChecked=true; calculator.UpdateLayout();
            Check(((WrapPanel)calculator.FindName("CalculatorScientificKeys")).IsVisible,"Scientific native controls appear");
            ((Button)calculator.FindName("CalculatorAngle")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); expression.Text="cos(pi)";
            ((Button)calculator.FindName("CalculatorEquals")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(((TextBox)calculator.FindName("CalculatorResult")).Text=="-1","Native radians toggle changes evaluation");
            Capture(calculator,Path.Combine(screenshotRoot,"calculator-scientific.png"));
            expression.Text="1/0"; ((Button)calculator.FindName("CalculatorEquals")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(((TextBlock)calculator.FindName("CalculatorStatus")).Text.Contains("zero"),"Native math error is visible");
            ((Button)calculator.FindName("CalculatorClearHistory")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(((ListBox)calculator.FindName("CalculatorHistory")).Items.Count==0,"Native clear history"); calculator.Close();
            var reminders=new RemindersWindow(null,reload); Show(reminders);
            ((Button)reminders.FindName("ReminderNew")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((TextBox)reminders.FindName("ReminderTitle")).Text="Native UI task";
            ((Button)reminders.FindName("ReminderSave")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(reload.List().Any(x=>x.Title=="Native UI task"),"Native reminder save persists");
            Capture(reminders,Path.Combine(screenshotRoot,"reminders.png"));
            ((CheckBox)reminders.FindName("ReminderScheduled")).IsChecked=true;
            ((DatePicker)reminders.FindName("ReminderDate")).SelectedDate=DateTime.Today.AddDays(1);
            ((TextBox)reminders.FindName("ReminderTime")).Text="25:90";
            ((Button)reminders.FindName("ReminderSave")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(((TextBlock)reminders.FindName("ReminderStatus")).Text.Contains("24-hour"),"Invalid native time rejected visibly");
            ((TextBox)reminders.FindName("ReminderTime")).Text="14:30";
            ((Button)reminders.FindName("ReminderSave")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(reload.List().Single(x=>x.Title=="Native UI task").DueUtc is not null,"Native due date persists");
            var dateControl=(DatePicker)reminders.FindName("ReminderDate");
            var datePart=(System.Windows.Controls.Primitives.DatePickerTextBox)dateControl.Template.FindName("PART_TextBox",dateControl);
            Check(datePart.Foreground.ToString()=="#FFFFFFFF" && datePart.Template is not null,"Date editor uses readable native dark theme");
            Capture(reminders,Path.Combine(screenshotRoot,"reminder-scheduled.png"));
            ((Button)reminders.FindName("ReminderSnooze")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(reload.List().Single(x=>x.Title=="Native UI task").SnoozedUntilUtc is not null,"Native snooze persists");
            ((Button)reminders.FindName("ReminderComplete")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(reload.List().Single(x=>x.Title=="Native UI task").Completed,"Native complete persists");
            ((Button)reminders.FindName("ReminderComplete")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!reload.List().Single(x=>x.Title=="Native UI task").Completed,"Native reopen persists");
            ((Button)reminders.FindName("ReminderDelete")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(reload.List().All(x=>x.Title!="Native UI task"),"Native delete persists"); reminders.Close();
            var reviewed=false; var snoozed=false; var alert=new ReminderAlertWindow(()=>reviewed=true,()=>snoozed=true);
            alert.UpdateCount(2); Show(alert); Capture(alert,Path.Combine(screenshotRoot,"reminder-alert.png"));
            ((Button)alert.FindName("ReminderAlertReview")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Check(reviewed,"Native alert review acts");
            alert=new ReminderAlertWindow(()=>{},()=>snoozed=true); Show(alert); ((Button)alert.FindName("ReminderAlertSnooze")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Check(snoozed,"Native alert snooze acts");
            app.Shutdown(); Console.WriteLine($"{assertions} everyday tool checks passed. Screenshots: {screenshotRoot}"); return 0;
        }
        catch(Exception error) { Console.Error.WriteLine(error); return 1; }
        finally { try { Directory.Delete(ProfilePaths.DataDirectory,true); } catch(IOException) {} }
    }
    private static void Capture(Window window,string path)
    {
        var frame=new System.Windows.Threading.DispatcherFrame();
        var settle=new System.Windows.Threading.DispatcherTimer { Interval=TimeSpan.FromMilliseconds(350) };
        settle.Tick+=(_,_)=> { settle.Stop(); frame.Continue=false; }; settle.Start(); System.Windows.Threading.Dispatcher.PushFrame(frame);
        window.UpdateLayout(); var bitmap=new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32);
        bitmap.Render(window); var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var output=File.Create(path); encoder.Save(output);
    }
    private static void Show(Window window)
    {
        window.Show(); window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle); window.UpdateLayout();
    }
}
namespace Corion.Shell
{
    internal class MainWindow : Window { internal void RestoreStudyToolFocus(System.Windows.IInputElement? opener) { } }
    internal static class ProfilePaths
    {
        internal static string DataDirectory { get; }=Path.Combine(Path.GetTempPath(),"Corion-Everyday-"+Guid.NewGuid().ToString("N"));
        internal static string CurrentDisplayName => "Test profile";
        internal static string FilePath(string name)=>Path.Combine(DataDirectory,name);
        internal static void AssertNoLinks(string path) { }
    }
    internal static class CrashLog { internal static void Write(string message,Exception? error=null,string? details=null) { Console.Error.WriteLine(message+error?.Message+details); } }
}
