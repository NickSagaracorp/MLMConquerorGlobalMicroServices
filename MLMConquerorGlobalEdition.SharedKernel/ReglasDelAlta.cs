namespace MLMConquerorGlobalEdition.SharedKernel;

/// <summary>
/// Las reglas del alta que antes vivian repetidas como literales en dos o mas sitios (riesgo de que
/// diverjan): una sola fuente. Vive en SharedKernel porque no necesita EF ni el dominio y la usan
/// SignupAPI, BizCenter y el motor de comisiones.
///
/// Quien cambia un valor aqui lo cambia para todos los que lo leen; cada constante dice quien la usa.
/// </summary>
/// <remarks>
/// Aun repiten estas reglas con literales (no se cambiaron porque su logica la corregia otro trabajo en
/// paralelo; pasarlos a leer de aqui es reemplazar el literal):
/// FastStartBonusService (EligibleLevelIds y el adelanto de W2/W3) y FastStartBonusSweepJob (niveles y adelanto);
/// CancelMembershipHandler y ProcessScheduledCancellationsJob (14 dias); el diferencial del Builder en
/// SponsorBonusService y BuilderBonusSweepJob, que es un algoritmo y no un literal.
/// </remarks>
public static class ReglasDelAlta
{
    /// <summary>
    /// Dias desde el alta en los que el patrocinador o el propio miembro pueden colocarlo a mano en el
    /// binario. Al vencer, lo coloca AutoPlacementJob. Lo leen PlaceMemberHandler (SignupAPI) y
    /// AutoPlacementJob (BizCenter).
    /// </summary>
    public const int PlazoDeColocacionDias = 30;

    /// <summary>
    /// Dias desde el pedido de alta en los que una cancelacion revierte las comisiones del alta
    /// (proteccion de contracargo).
    /// </summary>
    public const int VentanaDeReversionDias = 14;

    /// <summary>Niveles de membresia cuyo alta cuenta para el Fast Start Bonus: Elite (3) y Turbo (4).</summary>
    public static IReadOnlyList<int> NivelesConFastStart { get; } = [3, 4];

    /// <summary>Duracion de cada ventana normal del Fast Start Bonus (W1, W2 y W3).</summary>
    public const int VentanaFastStartDias = 7;

    /// <summary>Duracion de la W1 extendida (promocion) del Fast Start Bonus.</summary>
    public const int VentanaFastStartExtendidaDias = 14;

    /// <summary>
    /// Las ventanas iniciales del Fast Start Bonus de un ambassador recien dado de alta: W1 0-7 dias,
    /// W1 extendida 0-14, W2 7-14 y W3 14-21. Al pagarse un FSB, la ventana siguiente se adelanta desde
    /// ese momento con la misma duracion (<see cref="VentanaFastStartDias"/>).
    /// </summary>
    public static VentanasFastStart VentanasIniciales(DateTime alta) => new(
        W1Inicio:          alta,
        W1Fin:             alta.AddDays(VentanaFastStartDias),
        W1ExtendidaInicio: alta,
        W1ExtendidaFin:    alta.AddDays(VentanaFastStartExtendidaDias),
        W2Inicio:          alta.AddDays(VentanaFastStartDias),
        W2Fin:             alta.AddDays(2 * VentanaFastStartDias),
        W3Inicio:          alta.AddDays(2 * VentanaFastStartDias),
        W3Fin:             alta.AddDays(3 * VentanaFastStartDias));
}

/// <summary>Fechas de las ventanas del Fast Start Bonus.</summary>
public readonly record struct VentanasFastStart(
    DateTime W1Inicio, DateTime W1Fin,
    DateTime W1ExtendidaInicio, DateTime W1ExtendidaFin,
    DateTime W2Inicio, DateTime W2Fin,
    DateTime W3Inicio, DateTime W3Fin);
