using TvTracker.OpsPortal;

// tvtracker-ops: a management page for a developer's own machine. It asks each service whether it is up and what its
// alerts last found, and shows Catalog.API's ops figures, the accounts and the money, without the web app running.
// Nobody signs in, so it listens on this machine only (Properties/launchSettings.json) and is never deployed: the
// admins' dashboard is the web app's /ops.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddPortal();

var app = builder.Build();
app.MapPortal();
app.Run();
