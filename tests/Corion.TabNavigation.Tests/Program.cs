using System.Globalization;
using Corion.Shell;

var tests = new (string Name, Action Run)[]
{
    ("plain F11 toggles fullscreen", () => Equal(new(ShellAction.ToggleFullscreen), ShellShortcutResolver.Resolve(0x7A))),
    ("Escape is claimed only when the shell has a dismissible surface", () =>
    {
        Equal(default, ShellShortcutResolver.Resolve(0x1B));
        Equal(new(ShellAction.Escape), ShellShortcutResolver.Resolve(0x1B, escapeAvailable: true));
        Equal(new(ShellAction.Performance), ShellShortcutResolver.Resolve(0x1B, shift: true, escapeAvailable: true));
    }),
    ("established Control commands stay available", () =>
    {
        Equal(new(ShellAction.NewTab), ShellShortcutResolver.Resolve(0x54, control: true));
        Equal(new(ShellAction.CloseTab), ShellShortcutResolver.Resolve(0x57, control: true));
        Equal(new(ShellAction.FocusAddress), ShellShortcutResolver.Resolve(0x4C, control: true));
    }),
    ("private tab and tab search require Control plus Shift", () =>
    {
        Equal(new(ShellAction.NewPrivateTab), ShellShortcutResolver.Resolve(0x50, control: true, shift: true));
        Equal(new(ShellAction.SearchTabs), ShellShortcutResolver.Resolve(0x41, control: true, shift: true));
        Equal(default, ShellShortcutResolver.Resolve(0x50, control: true));
        Equal(default, ShellShortcutResolver.Resolve(0x41, control: true));
    }),
    ("Control Tab directions match visible tab order", () =>
    {
        Equal(new(ShellAction.NextTab), ShellShortcutResolver.Resolve(0x09, control: true));
        Equal(new(ShellAction.PreviousTab), ShellShortcutResolver.Resolve(0x09, control: true, shift: true));
    }),
    ("Control Page Down and Page Up are alternate tab shortcuts", () =>
    {
        Equal(new(ShellAction.NextTab), ShellShortcutResolver.Resolve(0x22, control: true));
        Equal(new(ShellAction.PreviousTab), ShellShortcutResolver.Resolve(0x21, control: true));
        Equal(default, ShellShortcutResolver.Resolve(0x22, control: true, shift: true));
        Equal(default, ShellShortcutResolver.Resolve(0x21, control: true, shift: true));
    }),
    ("Control 1 through 9 retains its requested tab number", () =>
    {
        for (var number = 1; number <= 9; number++)
            Equal(new(ShellAction.SelectNumberedTab, number), ShellShortcutResolver.Resolve(0x30 + number, control: true));
        Equal(new(ShellAction.ZoomReset), ShellShortcutResolver.Resolve(0x30, control: true));
    }),
    ("additional Alt and Windows modifiers never consume OS or site shortcuts", () =>
    {
        foreach (var key in new[] { 0x7A, 0x1B, 0x54, 0x57, 0x4C, 0x50, 0x41, 0x09, 0x21, 0x22, 0x31, 0x39 })
            foreach (var control in new[] { false, true })
                foreach (var shift in new[] { false, true })
                {
                    // Shift+Alt+T is Chrome's "focus toolbar" (QA COR-013); every other Alt combo here stays free.
                    if (!(key == 0x54 && shift && !control))
                        Equal(default, ShellShortcutResolver.Resolve(key, control, shift, alt: true, escapeAvailable: true));
                    Equal(default, ShellShortcutResolver.Resolve(key, control, shift, windows: true, escapeAvailable: true));
                }
    }),
    ("standard browser shortcuts from the QA report resolve, and AltGr never does", () =>
    {
        Equal(new ShellShortcut(ShellAction.GoHome), ShellShortcutResolver.Resolve(0x24, alt: true));
        Equal(new ShellShortcut(ShellAction.OpenMenu), ShellShortcutResolver.Resolve(0x46, alt: true));
        Equal(new ShellShortcut(ShellAction.OpenMenu), ShellShortcutResolver.Resolve(0x45, alt: true));
        Equal(new ShellShortcut(ShellAction.FocusAddress), ShellShortcutResolver.Resolve(0x44, alt: true));
        Equal(new ShellShortcut(ShellAction.SystemMenu), ShellShortcutResolver.Resolve(0x20, alt: true));
        Equal(new ShellShortcut(ShellAction.FocusToolbar), ShellShortcutResolver.Resolve(0x54, shift: true, alt: true));
        Equal(new ShellShortcut(ShellAction.SplitView), ShellShortcutResolver.Resolve(0x4E, shift: true, alt: true));
        Equal(new ShellShortcut(ShellAction.FocusToolbar), ShellShortcutResolver.Resolve(0x79));
        Equal(new ShellShortcut(ShellAction.CycleFocus), ShellShortcutResolver.Resolve(0x75));
        Equal(new ShellShortcut(ShellAction.CycleFocusBack), ShellShortcutResolver.Resolve(0x75, shift: true));
        Equal(new ShellShortcut(ShellAction.CloseTab), ShellShortcutResolver.Resolve(0x73, control: true));
        Equal(new ShellShortcut(ShellAction.BookmarkPage), ShellShortcutResolver.Resolve(0x44, control: true));
        Equal(new ShellShortcut(ShellAction.BookmarkAllTabs), ShellShortcutResolver.Resolve(0x44, control: true, shift: true));
        Equal(new ShellShortcut(ShellAction.FocusAddress), ShellShortcutResolver.Resolve(0x45, control: true));
        Equal(new ShellShortcut(ShellAction.Profiles), ShellShortcutResolver.Resolve(0x4D, control: true, shift: true));
        // Ctrl+Alt is AltGr on many layouts: typing @, €, { etc. must never be swallowed.
        foreach (var key in new[] { 0x44, 0x45, 0x46, 0x51, 0x32, 0x37 })
            Equal(default, ShellShortcutResolver.Resolve(key, control: true, alt: true));
    }),
    ("plain letters stay untouched and established shifted commands resolve", () =>
    {
        foreach (var key in new[] { 0x54, 0x57, 0x4C, 0x31, 0x39 })
        {
            Equal(default, ShellShortcutResolver.Resolve(key));
            // Ctrl+Shift+T reopens a closed tab; Ctrl+Shift+L opens the 4.0 unified library search.
            Equal(key switch { 0x54 => new(ShellAction.ReopenClosedTab), 0x4C => new(ShellAction.UnifiedLibrary), _ => default },
                ShellShortcutResolver.Resolve(key, control: true, shift: true));
        }
        Equal(default, ShellShortcutResolver.Resolve(0x7A, control: true));
        Equal(default, ShellShortcutResolver.Resolve(0x7A, shift: true));
        Equal(new(ShellAction.Find), ShellShortcutResolver.Resolve(0x46, control: true));
    }),
    ("held keys repeat only ordered tab traversal and incremental zoom", () =>
    {
        foreach (var action in Enum.GetValues<ShellAction>())
            Equal(action is ShellAction.NextTab or ShellAction.PreviousTab or ShellAction.ZoomIn or ShellAction.ZoomOut, new ShellShortcut(action).AllowsRepeat);
    }),
    ("empty and whitespace queries show the full tab list", () =>
    {
        foreach (var query in new string?[] { null, "", " ", "\t\r\n" })
            Equal(true, TabSearch.Matches("", "", "", query));
    }),
    ("each search token may match a different displayed field", () =>
    {
        Equal(true, TabSearch.Matches("Course Notes", "https://school.example/reading", "Private Sleeping", "course school private"));
        Equal(true, TabSearch.Matches("Course Notes", "https://school.example/reading", "Private Sleeping", "  notes\tREADING\n sleeping  "));
        Equal(false, TabSearch.Matches("Course Notes", "https://school.example/reading", "Private Sleeping", "course github"));
    }),
    ("search uses literal fragments without regex or cross-field concatenation", () =>
    {
        Equal(true, TabSearch.Matches("C++ Reference [Draft]", "example.test", "", "C++ [Draft]"));
        Equal(false, TabSearch.Matches("Course", "Notes", "", "CourseNotes"));
        Equal(false, TabSearch.Matches("Course", "example.test", "", ".*"));
    }),
    ("search comparison is stable under Turkish system culture", () =>
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            Equal(true, TabSearch.Matches("INBOX", "MAIL.EXAMPLE", "Private", "inbox mail"));
        }
        finally { CultureInfo.CurrentCulture = original; }
    }),
    ("search rank favors exact title or address then prefix then fragment then state", () =>
    {
        var exact = TabSearch.Score("Notes", "example.test", "", "notes");
        var addressExact = TabSearch.Score("Document", "notes", "", "notes");
        var prefix = TabSearch.Score("Notes for class", "example.test", "", "notes");
        var addressPrefix = TabSearch.Score("Document", "notes.example", "", "notes");
        var fragment = TabSearch.Score("Class notes", "example.test", "", "notes");
        var stateOnly = TabSearch.Score("Document", "example.test", "Notes", "notes");
        Greater(exact, prefix);
        Greater(addressExact, addressPrefix);
        Greater(prefix, fragment);
        Greater(addressPrefix, fragment);
        Greater(fragment, stateOnly);
        Greater(stateOnly, -1);
    }),
    ("ranking requires every token and treats empty input as unranked", () =>
    {
        Equal(-1, TabSearch.Score("Notes", "example.test", "Private", "notes absent"));
        Equal(0, TabSearch.Score("Notes", "example.test", "Private", null));
        Equal(0, TabSearch.Score("Notes", "example.test", "Private", "\t "));
        Greater(TabSearch.Score("Notes", "school.example", "Private", "notes school private"), -1);
    }),
    ("ranking is independent of letter case and whitespace separators", () =>
    {
        Equal(TabSearch.Score("Course Notes", "example.test", "Private", "course notes"),
            TabSearch.Score("Course Notes", "example.test", "Private", "  COURSE\tNOTES  "));
        Equal(TabSearch.Score("Class Notes", "first.example", "Private", "notes"),
            TabSearch.Score("Study Notes", "second.example", "Sleeping", "notes"));
    }),
    ("empty navigation lists have no target", () =>
    {
        Equal(-1, TabNavigation.GetRelativeIndex(0, 0, 1));
        Equal(-1, TabNavigation.GetRelativeIndex(0, 0, -1));
        Equal(-1, TabNavigation.GetNumberedIndex(0, 1));
        Equal(-1, TabNavigation.GetRelativeIndex(-1, 0, 1));
    }),
    ("relative traversal wraps once across both edges", () =>
    {
        Equal(0, TabNavigation.GetRelativeIndex(5, 4, 1));
        Equal(4, TabNavigation.GetRelativeIndex(5, 0, -1));
        Equal(3, TabNavigation.GetRelativeIndex(5, 2, 1));
        Equal(1, TabNavigation.GetRelativeIndex(5, 2, -1));
        Equal(0, TabNavigation.GetRelativeIndex(1, 0, 1));
        Equal(0, TabNavigation.GetRelativeIndex(1, 0, -1));
    }),
    ("missing active tab starts at the first or last eligible entry", () =>
    {
        Equal(0, TabNavigation.GetRelativeIndex(5, -1, 1));
        Equal(4, TabNavigation.GetRelativeIndex(5, -1, -1));
        Equal(0, TabNavigation.GetRelativeIndex(5, 9, 1));
        Equal(4, TabNavigation.GetRelativeIndex(5, 9, -1));
    }),
    ("relative traversal safely normalizes large steps", () =>
    {
        Equal(2, TabNavigation.GetRelativeIndex(5, 0, 12));
        Equal(3, TabNavigation.GetRelativeIndex(5, 0, -12));
        Equal(2, TabNavigation.GetRelativeIndex(5, 0, int.MaxValue));
        Equal(2, TabNavigation.GetRelativeIndex(5, 0, int.MinValue));
        Equal(2, TabNavigation.GetRelativeIndex(5, 2, 0));
        Equal(-1, TabNavigation.GetRelativeIndex(5, -1, 0));
    }),
    ("numbered selection is bounded and nine means last", () =>
    {
        Equal(0, TabNavigation.GetNumberedIndex(12, 1));
        Equal(7, TabNavigation.GetNumberedIndex(12, 8));
        Equal(11, TabNavigation.GetNumberedIndex(12, 9));
        Equal(2, TabNavigation.GetNumberedIndex(3, 9));
        Equal(0, TabNavigation.GetNumberedIndex(1, 9));
        Equal(-1, TabNavigation.GetNumberedIndex(3, 4));
        Equal(-1, TabNavigation.GetNumberedIndex(12, 0));
        Equal(-1, TabNavigation.GetNumberedIndex(12, 10));
    })
};

var failures = 0;
foreach (var (name, run) in tests)
{
    try
    {
        run();
        Console.WriteLine("PASS " + name);
    }
    catch (Exception error)
    {
        failures++;
        Console.Error.WriteLine("FAIL " + name + ": " + error.Message);
    }
}
Console.WriteLine($"{tests.Length - failures}/{tests.Length} checks passed.");
return failures == 0 ? 0 : 1;

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"Expected {expected}; got {actual}.");
}

static void Greater(int actual, int lowerBound)
{
    if (actual <= lowerBound)
        throw new InvalidOperationException($"Expected {actual} to rank above {lowerBound}.");
}
