using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace StudyJournal.Data;

public class Post
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";          // Markdown
    public string? ImagePath { get; set; }          // e.g. /uploads/abc.jpg
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<Tag> Tags { get; set; } = new();
    public List<Comment> Comments { get; set; } = new();
}

public class Tag
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public List<Post> Posts { get; set; } = new();
}

public class Comment
{
    public int Id { get; set; }
    public int PostId { get; set; }
    public string Author { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public bool Approved { get; set; } = true;      // set false by default if you want moderation
}

public class CommentInput
{
    [Required, StringLength(50)] public string Author { get; set; } = "";
    [Required, StringLength(1000)] public string Text { get; set; } = "";
    public string? Website { get; set; }            // honeypot: real people leave it empty
}

public class AppDb : DbContext
{
    public AppDb(DbContextOptions<AppDb> o) : base(o) { }
    public DbSet<Post> Posts => Set<Post>();
    public DbSet<Tag> Tags => Set<Tag>();
    public DbSet<Comment> Comments => Set<Comment>();

    protected override void OnModelCreating(ModelBuilder b)
        => b.Entity<Tag>().HasIndex(t => t.Name).IsUnique();
}
