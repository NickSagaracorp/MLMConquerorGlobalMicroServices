namespace MLMConquerorGlobalEdition.SharedKernel.Server.Behaviors;

/// <summary>
/// Reconoce una excepcion de dominio (<c>MLMConquerorGlobalEdition.Domain.Exceptions.DomainException</c> o una
/// derivada) sin referenciar el proyecto Domain: SharedKernel.Server no depende de el y anadir la referencia
/// cambiaria los lockfiles de todos los servicios. Se busca el tipo base por su nombre completo; una prueba
/// (Signups.Tests, CorreccionesDelAltaTests) comprueba que el nombre coincide con el tipo real, asi que un
/// cambio de nombre no puede pasar en silencio.
///
/// Una excepcion de dominio es un error de negocio con codigo propio (sitio replicado ocupado, ventana de
/// colocacion vencida...): la responde DomainExceptionMiddleware con 422 y su codigo, no ErrorHandlingBehavior
/// como INTERNAL_ERROR.
/// </summary>
public static class DomainExceptionMarker
{
    public const string TypeName = "MLMConquerorGlobalEdition.Domain.Exceptions.DomainException";

    public static bool Is(Exception ex)
    {
        for (var t = ex.GetType(); t is not null; t = t.BaseType)
            if (t.FullName == TypeName)
                return true;
        return false;
    }
}
