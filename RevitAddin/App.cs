using Autodesk.Revit.UI;

namespace BimCatalog.Revit;

public sealed class App : IExternalApplication
{
    public Result OnStartup(UIControlledApplication application)
    {
        const string tab = "BIM Каталог";
        try { application.CreateRibbonTab(tab); } catch (Autodesk.Revit.Exceptions.ArgumentException) { }
        var panel = application.CreateRibbonPanel(tab, "Семейства");
        var assembly = typeof(App).Assembly.Location;
        panel.AddItem(new PushButtonData("OpenCatalog", "Открыть\nкаталог", assembly, typeof(OpenCatalogCommand).FullName!));
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;
}
