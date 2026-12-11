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

// ---- helpers ----
async Task<string?> SaveImage(IFormFile? image)
{
    if (image is not { Length: > 0 and < 5_000_000 }) return null;
    var ext = Path.GetExtension(image.FileName).ToLowerInvariant();
    if (!new[] { ".jpg", ".jpeg", ".png", ".webp", ".gif" }.Contains(ext)) return null;
    var name = $"{Guid.NewGuid():N}{ext}";
    await using var fs = File.Create(Path.Combine(uploads, name));
    await image.CopyToAsync(fs);
    return "/uploads/" + name;
}

void DeleteImage(string? path)
{
    if (path is null) return;
    var file = Path.Combine(uploads, Path.GetFileName(path));
    if (File.Exists(file)) File.Delete(file);
}

async Task<List<Tag>> ResolveTags(string? tags, AppDb db)
{
    var result = new List<Tag>();
    var names = Regex.Split(tags ?? "", @"[\s,#]+").Where(x => x.Length > 0)
                     .Select(x => x.ToLowerInvariant()).Distinct();
    foreach (var n in names)
        result.Add(await db.Tags.FirstOrDefaultAsync(t => t.Name == n) ?? new Tag { Name = n });
    return result;
}

// ---- create ----
app.MapPost("/admin/post", async ([FromForm] string title, [FromForm] string body, [FromForm] string? tags,
                                  IFormFile? image, AppDb db) =>
{
    var post = new Post { Title = title.Trim(), Body = body.Trim(), ImagePath = await SaveImage(image) };
    post.Tags = await ResolveTags(tags, db);
    db.Posts.Add(post);
    await db.SaveChangesAsync();
    return Results.Redirect($"/post/{post.Id}");
}).RequireAuthorization();

// ---- edit ----
app.MapPost("/admin/update/{id:int}", async (int id, [FromForm] string title, [FromForm] string body,
                                             [FromForm] string? tags, [FromForm] string? removeImage,
                                             IFormFile? image, AppDb db) =>
{
    var post = await db.Posts.Include(p => p.Tags).FirstOrDefaultAsync(p => p.Id == id);
    if (post is null) return Results.Redirect("/admin");

    post.Title = title.Trim();
    post.Body = body.Trim();

    var newImage = await SaveImage(image);
    if (newImage is not null || removeImage == "on")
    {
        DeleteImage(post.ImagePath);
        post.ImagePath = newImage;          // null when only removing
    }

    post.Tags.Clear();
    foreach (var t in await ResolveTags(tags, db)) post.Tags.Add(t);

    await db.SaveChangesAsync();
    return Results.Redirect($"/post/{post.Id}");
}).RequireAuthorization();

app.MapPost("/admin/delete/{id:int}", async (int id, [FromForm] string confirm, AppDb db) =>
{
    var post = await db.Posts.FindAsync(id);
    if (post is not null)
    {
        DeleteImage(post.ImagePath);
        db.Posts.Remove(post);          // its comments and tag links are removed by cascade
        await db.SaveChangesAsync();
    }
    return Results.Redirect("/admin");
}).RequireAuthorization();

app.MapRazorComponents<App>();
app.Run();
