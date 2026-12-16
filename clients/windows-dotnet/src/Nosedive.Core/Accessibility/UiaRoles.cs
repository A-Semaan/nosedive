namespace Nosedive.Core.Accessibility;

/// <summary>UI Automation control type ids (UIA_*ControlTypeId) to the brain's role names.</summary>
public static class UiaRoles
{
    public const int Button = 50000, Calendar = 50001, CheckBox = 50002, ComboBox = 50003, Edit = 50004,
        Hyperlink = 50005, Image = 50006, ListItem = 50007, List = 50008, Menu = 50009, MenuBar = 50010,
        MenuItem = 50011, ProgressBar = 50012, RadioButton = 50013, ScrollBar = 50014, Slider = 50015,
        Spinner = 50016, StatusBar = 50017, Tab = 50018, TabItem = 50019, Text = 50020, ToolBar = 50021,
        ToolTip = 50022, Tree = 50023, TreeItem = 50024, Custom = 50025, Group = 50026, Thumb = 50027,
        DataGrid = 50028, DataItem = 50029, Document = 50030, SplitButton = 50031, Window = 50032,
        Pane = 50033, Header = 50034, HeaderItem = 50035, Table = 50036, TitleBar = 50037, Separator = 50038;

    public static string FromControlType(int controlType) => controlType switch
    {
        Button or SplitButton => "button",
        Edit => "field",
        Document => "document", // a whole page or document: not a text field for the focus check
        Hyperlink => "link",
        TabItem => "tab",
        MenuItem => "menuitem",
        DataItem => "cell",
        ListItem or TreeItem => "row",
        CheckBox => "checkbox",
        RadioButton => "radio",
        ComboBox => "combobox",
        Slider or Spinner => "slider",
        Text => "text",
        Image => "image",
        Window => "window",
        _ => "group",
    };

    /// <summary>Only plain text inputs have their value read, never a password field or anything under one.</summary>
    public static bool ReadsValue(int controlType, bool isPassword, bool underPassword) =>
        !isPassword && !underPassword && controlType is Edit or ComboBox;

    public static bool IsTextInput(string role) => role is "field" or "combobox" or "document";
}
