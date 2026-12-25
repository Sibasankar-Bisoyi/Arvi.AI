namespace Arvi.Infrastructure.Persistence;

// Optional fault injection at durable boundaries for isolated integration tests.
public class DatabaseManagementHooks
{
    public virtual void BeforeBackupPublication() { }
    public virtual void BeforeRestoreReplacement() { }
    public virtual void AfterRestoreReplacement() { }
    public virtual void BeforeMigration() { }
}
