using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.Import;

// BGL Import CLI — approved workbook ko local SQLite DB me import karta hai
// (wahi importer jo Dashboard button use karta hai). Read-only source; idempotent.
if (args.Length < 1)
{
    Console.WriteLine("Usage: ImportCli <workbook.xlsx>");
    return 2;
}

var workbookPath = Path.GetFullPath(args[0]);
if (!File.Exists(workbookPath))
{
    Console.WriteLine($"Workbook not found: {workbookPath}");
    return 2;
}

var database = new DatabaseService(DatabaseService.DefaultPath);
database.Initialize();

var result = new WorkbookImporter().Import(workbookPath, database);
Console.WriteLine(result.Reconciliation.SummaryText());
Console.WriteLine(result.Success ? "IMPORT OK" : $"IMPORT FAILED: {result.Error}");
return result.Success ? 0 : 1;
