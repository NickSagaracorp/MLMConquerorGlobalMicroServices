using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Identity;

namespace MLMConquerorGlobalEdition.SignupAPI.Services;

/// <summary>
/// El usuario de Identity del alta, creado DENTRO de la misma transaccion que el perfil, el pedido, la suscripcion y
/// el nodo (la que abre GenealogyChildrenGate). Antes se creaba despues de confirmar: si Identity fallaba (por
/// ejemplo dos altas a la vez con el mismo correo) quedaban un perfil Pending, su pedido y su nodo sin usuario, y el
/// aviso a la linea ya habia salido. Ahora, si Identity falla, se deshace todo.
///
/// UserManager guarda con el mismo AppDbContext del alta (AddEntityFrameworkStores&lt;AppDbContext&gt;, ambos con
/// ambito de peticion), asi que su SaveChanges va dentro de la transaccion abierta.
///
/// Dos altas con el mismo correo bajo patrocinadores distintos no comparten el candado del patrocinador: el
/// candado <c>signup-email:{CORREO}</c> (sp_getapplock, dueno Transaction) las serializa, y dentro se vuelve a
/// mirar si el correo ya existe. El indice unico de AspNetUsers (UserNameIndex) queda de red: su violacion
/// tambien es EMAIL_TAKEN.
/// </summary>
public static class SignupAccount
{
    public const string EmailTakenCode = "EMAIL_TAKEN";
    public const string EmailTakenMessage = "This email is already registered.";
    public const string IdentityCreateFailedCode = "IDENTITY_CREATE_FAILED";
    public const int EmailLockTimeoutMs = 15000;

    /// <summary>El nombre del candado del correo.</summary>
    public static string EmailResource(string email) => $"signup-email:{email.Trim().ToUpperInvariant()}";

    /// <summary>
    /// Toma el candado del correo dentro de la transaccion en curso. Sin SQL Server o sin transaccion
    /// (InMemory en las pruebas) no hace nada.
    /// </summary>
    /// <exception cref="SignupEmailBusyException">Si no se obtuvo el candado a tiempo.</exception>
    public static async Task LockEmailAsync(AppDbContext db, string email, CancellationToken ct)
    {
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is null)
            return;

        var resource = EmailResource(email);
        var result = await db.Database
            .SqlQuery<int>($"DECLARE @r int; EXEC @r = sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = {EmailLockTimeoutMs}; SELECT @r AS [Value]")
            .ToListAsync(ct);
        if (result.Count != 1 || result[0] < 0)
            throw new SignupEmailBusyException();
    }

    /// <summary>El usuario inactivo y sin correo confirmado del alta; se activa al pagar.</summary>
    public static ApplicationUser NewInactiveUser(string email, string memberId, DateTime now) => new()
    {
        Id                 = Guid.NewGuid().ToString(),
        UserName           = email,
        NormalizedUserName = email.ToUpperInvariant(),
        Email              = email,
        NormalizedEmail    = email.ToUpperInvariant(),
        EmailConfirmed     = false,
        MemberProfileId    = memberId,
        IsActive           = false,
        CreationDate       = now,
        CreatedBy          = email
    };

    /// <summary>
    /// Crea el usuario y le asigna el rol. Devuelve null si todo fue bien, o el codigo y el mensaje del fallo
    /// (EMAIL_TAKEN si Identity lo rechaza por correo o usuario repetido).
    /// </summary>
    public static async Task<(string Code, string Message)?> CreateAsync(
        UserManager<ApplicationUser> userManager, ApplicationUser user, string password, string role)
    {
        IdentityResult created;
        try
        {
            created = await userManager.CreateAsync(user, password);
        }
        catch (DbUpdateException ex) when (IsDuplicateIdentity(ex))
        {
            return (EmailTakenCode, EmailTakenMessage);
        }

        if (!created.Succeeded)
        {
            if (created.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName"))
                return (EmailTakenCode, EmailTakenMessage);
            return (IdentityCreateFailedCode, string.Join("; ", created.Errors.Select(e => e.Description)));
        }

        var inRole = await userManager.AddToRoleAsync(user, role);
        if (inRole is not null && !inRole.Succeeded)
            return (IdentityCreateFailedCode, string.Join("; ", inRole.Errors.Select(e => e.Description)));
        return null;
    }

    /// <summary>El indice unico de AspNetUsers rechazo el usuario: otro con el mismo correo llego antes.</summary>
    public static bool IsDuplicateIdentity(DbUpdateException ex)
        => ex.InnerException?.Message is { } m
           && (m.Contains("UserNameIndex", StringComparison.OrdinalIgnoreCase)
               || m.Contains("EmailIndex", StringComparison.OrdinalIgnoreCase));
}

/// <summary>Otra alta con el mismo correo tiene el candado mas de lo esperado. 409, reintentar.</summary>
public sealed class SignupEmailBusyException()
    : Exception("Another signup with this email is in progress.");

/// <summary>Deshacer un alta guardada cuando no hay transaccion que deshacer (InMemory en las pruebas).</summary>
public static class SignupRollback
{
    /// <summary>
    /// Sin transaccion (InMemory, o una abierta por quien llama) borra las filas que el alta acaba de guardar. Con
    /// transaccion propia no hace nada: basta con no confirmarla. Siempre deja el contexto sin seguimiento.
    /// </summary>
    public static async Task DiscardAsync(AppDbContext db, bool ownTransaction, IReadOnlyCollection<object> saved)
    {
        if (!ownTransaction && saved.Count > 0)
        {
            db.RemoveRange(saved);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        db.ChangeTracker.Clear();
    }
}
