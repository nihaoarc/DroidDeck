using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;

internal static class PresetTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }

    private static Button FindReset(DependencyObject parent)
    {
        var button = parent as Button;
        if (button != null && Object.Equals(button.Content, "恢复默认")) return button;
        foreach (object node in LogicalTreeHelper.GetChildren(parent))
        {
            var child = node as DependencyObject;
            if (child == null) continue;
            var found = FindReset(child);
            if (found != null) return found;
        }
        return null;
    }

    private static void Reset(KeyEditor editor)
    {
        var button = FindReset(editor);
        if (button == null) throw new InvalidOperationException("Missing reset button");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    public static void Run()
    {
        // Use the isolated data directory initialized by DeckTests.
        var preset = GameMap.Load(true);
        var custom = GameMap.Default(true);
        custom.Actions[0].X = .71;
        custom.Actions[0].Key = 'J';
        custom.Save(true);
        var path = Path.Combine(Program.Root, "game-landscape.xml");
        string oldXml = File.ReadAllText(path);
        var editor = new KeyEditor(GameMap.Load(true), true);
        Check(GameProfiles.Same(editor.Draft, custom), "existing custom one-key layout kept");
        Reset(editor);
        Check(GameProfiles.Same(editor.Draft, preset) && editor.Draft.Actions.Count == 6,
            "reset restores all six landscape keys and coordinates");
        editor.Close();
        Check(File.ReadAllText(path) == oldXml, "cancel reset preserves saved layout");

        var other = GameProfiles.Create("重置测试");
        editor = new KeyEditor(custom, true);
        editor.SelectInTest(other);
        editor.Draft.Actions[0].Key = 'K';
        Reset(editor);
        Check(GameProfiles.Same(editor.Draft, GameMap.Default(true)) && GameProfiles.CurrentId == "egg",
            "uncommitted selection uses its own one-key default");
        editor.Close();

        editor = new KeyEditor(GameMap.Load(false), false);
        Reset(editor);
        Check(GameProfiles.Same(editor.Draft, GameMap.Default(false)), "portrait defaults remain independent");
        editor.Close();

        GameProfiles.Select(other.Id);
        editor = new KeyEditor(GameMap.Load(true), true);
        editor.SelectInTest(GameProfiles.All()[0]);
        Reset(editor);
        editor.SaveInTest();
        Check(editor.Saved && GameProfiles.CurrentId == "egg" && GameProfiles.Same(GameMap.Load(true), preset),
            "reset and save reopens the original egg preset");
        Check(File.ReadAllText(path + ".bak") == oldXml, "reset preserves the previous valid XML in the backup");

        File.WriteAllText(path, "<broken>");
        Check(GameProfiles.Same(GameMap.Load(true), custom), "invalid primary recovers previous layout");
        preset.Save(true);
        Check(File.ReadAllText(path + ".bak") == oldXml && GameProfiles.Same(GameMap.Load(true), preset),
            "repair preserves valid backup");
        foreach (string axis in new[] { "X", "Y" })
        {
            var doc = new System.Xml.XmlDocument();
            doc.Load(path);
            doc.DocumentElement.RemoveChild(doc.DocumentElement[axis]);
            doc.Save(path);
            Check(GameProfiles.Same(GameMap.Load(true), custom), "missing stick " + axis + " recovers previous layout");
            preset.Save(true);
            Check(File.ReadAllText(path + ".bak") == oldXml, "missing " + axis + " never overwrites a valid backup");
        }
    }
}
