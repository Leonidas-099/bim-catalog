using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.UI;
using System.Windows;
using System.Windows.Controls;
using System.Text.Json;

namespace BimCatalog.Revit;

[Transaction(TransactionMode.Manual)]
public sealed class OpenCatalogCommand : IExternalCommand
{
    // Для production вынесите эти значения в конфигурацию пользователя или защищённое хранилище.
    private static readonly AddinConfig Config = LoadConfig();

    private static AddinConfig LoadConfig()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "BimCatalog.Revit.json");
        if (!File.Exists(path)) return new AddinConfig("http://localhost:8000/", string.Empty);
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        var baseUrl = root.TryGetProperty("baseUrl", out var url) ? url.GetString() : null;
        var token = root.TryGetProperty("apiToken", out var apiToken) ? apiToken.GetString() : null;
        return new AddinConfig(string.IsNullOrWhiteSpace(baseUrl) ? "http://localhost:8000/" : baseUrl, token ?? string.Empty);
    }

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        try
        {
            new CatalogWindow(commandData.Application.ActiveUIDocument.Document, new ApiClient(Config.BaseUrl, Config.ApiToken)).ShowDialog();
            return Result.Succeeded;
        }
        catch (Exception error) { message = error.Message; return Result.Failed; }
    }
}

public sealed class CatalogWindow : Window
{
    private readonly Document document;
    private readonly ApiClient api;
    private readonly ListBox list = new() { DisplayMemberPath = "Label", MinWidth = 520, MinHeight = 300 };
    private readonly TextBox search = new() { MinWidth = 240 };
    private readonly ComboBox discipline = new() { Width = 170, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBox year = new() { Width = 80, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock status = new() { Margin = new Thickness(0, 8, 0, 0) };
    private IReadOnlyList<FamilyItem> families = [];
    private IReadOnlyList<CatalogEntry> entries = [];

    public CatalogWindow(Document document, ApiClient api)
    {
        this.document = document; this.api = api;
        Title = "BIM Каталог семейств"; Width = 760; Height = 500; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        discipline.Items.Add("Все разделы"); foreach (var item in new[] { "Архитектура", "Конструкции", "Инженерные системы", "Общие" }) discipline.Items.Add(item); discipline.SelectedIndex = 0;
        var find = new Button { Content = "Найти", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(8, 0, 0, 0) }; find.Click += async (_, _) => await Refresh();
        var load = new Button { Content = "Загрузить в проект", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(8, 0, 0, 0), IsDefault = true }; load.Click += async (_, _) => await LoadSelected();
        var request = new Button { Content = "Создать заявку", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(8, 0, 0, 0) }; request.Click += async (_, _) => await CreateRequest();
        var layout = new DockPanel { Margin = new Thickness(18) }; var controls = new StackPanel { Orientation = Orientation.Horizontal };
        controls.Children.Add(search); controls.Children.Add(discipline); controls.Children.Add(year); controls.Children.Add(find); controls.Children.Add(load); controls.Children.Add(request);
        DockPanel.SetDock(controls, Dock.Top); layout.Children.Add(controls); layout.Children.Add(list); DockPanel.SetDock(status, Dock.Bottom); layout.Children.Add(status); Content = layout;
        Loaded += async (_, _) =>
        {
            if (!api.HasToken)
            {
                var login = new RevitLoginWindow();
                if (login.ShowDialog() != true) { Close(); return; }
                try { await api.LoginAsync(login.Username, login.Password); }
                catch (Exception error) { status.Text = $"Ошибка входа: {error.Message}"; return; }
            }
            await Refresh();
        };
    }

    private async Task Refresh()
    {
        try { status.Text = "Загрузка каталога..."; int? parsedYear = int.TryParse(year.Text, out var value) ? value : null; families = await api.SearchAsync(search.Text, discipline.SelectedIndex == 0 ? null : discipline.Text, parsedYear);
            var loadedNames = new FilteredElementCollector(document).OfClass(typeof(Family)).Cast<Family>().Select(item => item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            entries = families.Select(item =>
            {
                var loadedFamily = new FilteredElementCollector(document).OfClass(typeof(Family)).Cast<Family>().FirstOrDefault(family => string.Equals(family.Name, item.Name, StringComparison.OrdinalIgnoreCase));
                return new CatalogEntry(item, FamilyRevisionStorage.GetState(loadedFamily, item.Revision));
            }).ToList();
            list.ItemsSource = entries; status.Text = $"Найдено: {families.Count}. В проекте: {entries.Count(item => item.IsLoaded)}"; }
        catch (Exception error) { status.Text = $"Ошибка каталога: {error.Message}"; }
    }


    private async Task CreateRequest()
    {
        var selected = list.SelectedItem as CatalogEntry;
        var dialog = new RevitRequestWindow(selected?.Family.Name);
        if (dialog.ShowDialog() != true) return;
        try
        {
            var id = await api.CreateRequestAsync(dialog.RequestType, dialog.TitleText, dialog.DescriptionText, selected?.Family.Id);
            status.Text = $"Заявка #{id} создана";
        }
        catch (Exception error) { status.Text = $"Ошибка создания заявки: {error.Message}"; }
    }

    private async Task LoadSelected()
    {
        if (list.SelectedItem is not CatalogEntry entry) { status.Text = "Выберите семейство"; return; }
        var item = entry.Family;
        try
        {
            status.Text = "Скачивание..."; var bytes = await api.DownloadAsync(item); var path = Path.Combine(Path.GetTempPath(), item.Filename); await File.WriteAllBytesAsync(path, bytes);
            using var transaction = new Transaction(document, "Загрузка семейства из BIM Каталога"); transaction.Start();
            if (!document.LoadFamily(path, out var loadedFamily)) throw new InvalidOperationException("Revit не загрузил семейство.");
            FamilyRevisionStorage.SetRevision(loadedFamily, item.Revision);
            transaction.Commit(); status.Text = $"Загружено: {item.Name} (редакция {item.Revision})";
        }
        catch (Exception error) { status.Text = $"Ошибка загрузки: {error.Message}"; }
    }
}

public sealed record CatalogEntry(FamilyItem Family, string State)
{
    public string Label => $"[{State}] {Family.Name} · Revit {Family.Year} · ред. {Family.Revision}";
    public bool IsLoaded => State != "Не загружено";
}

internal sealed record AddinConfig(string BaseUrl, string ApiToken);

internal static class FamilyRevisionStorage
{
    private static readonly Guid SchemaId = new("B8755C15-DF67-4C70-85A1-70573B3AE2DD");
    private const string FieldName = "CatalogRevision";

    public static string GetState(Family? family, int catalogRevision)
    {
        if (family is null) return "Не загружено";
        var schema = Schema.Lookup(SchemaId);
        if (schema is null) return "Загружено";
        var entity = family.GetEntity(schema);
        if (!entity.IsValid()) return "Загружено";
        var revision = entity.Get<int>(schema.GetField(FieldName));
        return revision < catalogRevision ? "Устарело" : "Актуально";
    }

    public static void SetRevision(Family family, int revision)
    {
        var schema = Schema.Lookup(SchemaId);
        if (schema is null)
        {
            var builder = new SchemaBuilder(SchemaId);
            builder.SetSchemaName("BimCatalogFamilyRevision");
            builder.AddSimpleField(FieldName, typeof(int));
            schema = builder.Finish();
        }
        var entity = new Entity(schema);
        entity.Set(schema.GetField(FieldName), revision);
        family.SetEntity(entity);
    }
}


public sealed class RevitLoginWindow : Window
{
    private readonly TextBox username = new() { MinWidth = 250 };
    private readonly PasswordBox password = new() { MinWidth = 250 };
    public string Username => username.Text.Trim();
    public string Password => password.Password;

    public RevitLoginWindow()
    {
        Title = "Вход в BIM Каталог"; Width = 380; Height = 220; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var login = new Button { Content = "Войти", IsDefault = true, Padding = new Thickness(12, 6, 12, 6) };
        login.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(Username) && Password.Length > 0) DialogResult = true; };
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new Label { Content = "Логин" }); panel.Children.Add(username); panel.Children.Add(new Label { Content = "Пароль" }); panel.Children.Add(password); panel.Children.Add(login); Content = panel;
    }
}


public sealed class RevitRequestWindow : Window
{
    private readonly ComboBox type = new() { MinWidth = 250 };
    private readonly TextBox title = new() { MinWidth = 250 };
    private readonly TextBox description = new() { MinWidth = 250, MinHeight = 90, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    public string RequestType => (type.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "issue";
    public string TitleText => title.Text.Trim();
    public string DescriptionText => description.Text.Trim();

    public RevitRequestWindow(string? familyName)
    {
        Title = "Новая заявка"; Width = 430; Height = 390; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        type.Items.Add(new ComboBoxItem { Content = "Ошибка в семействе", Tag = "issue" }); type.Items.Add(new ComboBoxItem { Content = "Изменение семейства", Tag = "change" }); type.Items.Add(new ComboBoxItem { Content = "Новое семейство", Tag = "new_family" }); type.SelectedIndex = 0;
        var send = new Button { Content = "Создать заявку", IsDefault = true, Padding = new Thickness(12, 6, 12, 6) }; send.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(TitleText) && !string.IsNullOrWhiteSpace(DescriptionText)) DialogResult = true; };
        var panel = new StackPanel { Margin = new Thickness(24) }; panel.Children.Add(new Label { Content = "Тип" }); panel.Children.Add(type); panel.Children.Add(new Label { Content = familyName is null ? "Заголовок" : $"Заголовок для {familyName}" }); panel.Children.Add(title); panel.Children.Add(new Label { Content = "Описание" }); panel.Children.Add(description); panel.Children.Add(send); Content = panel;
    }
}
