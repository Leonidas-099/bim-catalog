namespace BimCatalog.Revit;

public sealed record FamilyItem(int Id, string Name, string Discipline, string Category, string Description, int Revision, int Year, string Filename, string DownloadUrl);
public sealed record FamilyResponse(List<FamilyItem> Families);
