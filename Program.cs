using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using StudyJournal.Components;
using StudyJournal.Data;

var builder = WebApplication.CreateBuilder(args);

// Everything that must survive a redeploy lives in ./data (db, uploads, cookie keys)
var dataDir = Path.Combine(builder.Environment.ContentRootPath, "data");
var uploads = Path.Combine(dataDir, "uploads");
Directory.CreateDirectory(uploads);

builder.Services.AddRazorComponents();
builder.Services.AddDbContext<AppDb>(o => o.UseSqlite($"Data Source={Path.Combine(dataDir, "journal.db")}"));
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")));
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o => { o.LoginPath = "/login"; o.Cookie.HttpOnly = true; o.ExpireTimeSpan = TimeSpan.FromDays(14); });
builder.Services.AddAuthorization();
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownNetworks.Clear(); o.KnownProxies.Clear();   // we run behind the host's proxy
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    db.Database.EnsureCreated();
    if (!db.Posts.Any())
    {
        db.Posts.Add(new Post
        {
            Title = "Day 1: Starting my study journal",
            Body = "Today I started.\n\nI will post **small notes** here to keep myself going.",
            Tags = { new Tag { Name = "motivation" }, new Tag { Name = "dotnet" } }
        });
        db.SaveChanges();
    }
}

app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment()) { app.UseExceptionHandler("/Error"); app.UseHsts(); app.UseHttpsRedirection(); }
app.UseStaticFiles();
app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(uploads), RequestPath = "/uploads" });
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapPost("/login", async ([FromForm] string password, HttpContext ctx, IConfiguration cfg) =>
{
    if (!string.IsNullOrEmpty(password) && password == cfg["AdminPassword"])
    {
        var id = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "admin") }, CookieAuthenticationDefaults.AuthenticationScheme);
        await ctx.SignInAsync(new ClaimsPrincipal(id));
        return Results.Redirect("/admin");
    }
    return Results.Redirect("/login?error=1");
});

app.MapPost("/logout", async (HttpContext ctx) => { await ctx.SignOutAsync(); return Results.Redirect("/"); });

app.MapPost("/admin/post", async ([FromForm] string title, [FromForm] string body, [FromForm] string? tags,
                                  IFormFile? image, AppDb db) =>
{
    var post = new Post { Title = title.Trim(), Body = body.Trim() };

    if (image is { Length: > 0 and < 5_000_000 })
    {
        var ext = Path.GetExtension(image.FileName).ToLowerInvariant();
        if (new[] { ".jpg", ".jpeg", ".png", ".webp", ".gif" }.Contains(ext))
        {
            var name = $"{Guid.NewGuid():N}{ext}";
            await using var fs = File.Create(Path.Combine(uploads, name));
            await image.CopyToAsync(fs);
            post.ImagePath = "/uploads/" + name;
        }
    }

    var names = Regex.Split(tags ?? "", @"[\s,#]+").Where(s => s.Length > 0)
                     .Select(s => s.ToLowerInvariant()).Distinct();
    foreach (var n in names)
        post.Tags.Add(await db.Tags.FirstOrDefaultAsync(t => t.Name == n) ?? new Tag { Name = n });

    db.Posts.Add(post);
    await db.SaveChangesAsync();
    return Results.Redirect($"/post/{post.Id}");
}).RequireAuthorization();

app.MapPost("/admin/delete/{id:int}", async (int id, [FromForm] string confirm, AppDb db) =>
{
    var post = await db.Posts.FindAsync(id);
    if (post is not null)
    {
        if (post.ImagePath is not null)
        {
            var file = Path.Combine(uploads, Path.GetFileName(post.ImagePath));
            if (File.Exists(file)) File.Delete(file);
        }
        db.Posts.Remove(post);          // its comments and tag links are removed by cascade
        await db.SaveChangesAsync();
    }
    return Results.Redirect("/admin");
}).RequireAuthorization();

app.MapRazorComponents<App>();
app.Run();
