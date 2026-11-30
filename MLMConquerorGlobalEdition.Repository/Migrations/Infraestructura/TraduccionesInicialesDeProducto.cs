using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MLMConquerorGlobalEdition.Repository.Migrations.Infraestructura;

/// <summary>
/// La descripcion de los seis productos del catalogo en los ocho idiomas que no son ingles (decision de Nick,
/// 30-nov-2026: quien no lee ingles tiene que saber que compra). La inserta UNA vez la migracion
/// TraduccionesDeProducto; despues se editan en el admin (Productos, Traducciones) y lo que el admin borre no
/// vuelve a aparecer.
/// </summary>
/// <remarks>
/// <para>
/// Cada traduccion se hizo sobre un texto en ingles concreto, identificado por su SHA-256 (el de
/// <c>HASHBYTES('SHA2_256', Description)</c> sobre nvarchar, es decir UTF-16LE). La fila solo se inserta si la
/// descripcion del producto en esa base es EXACTAMENTE ese texto: si un entorno la cambio, el producto se queda
/// sin traduccion (sale el ingles) en vez de recibir una que no dice lo mismo.
/// </para>
/// <para>
/// CONGELADO: es la foto de una migracion. Cambiar un texto aqui no cambia las bases ya migradas; las
/// correcciones se hacen en el admin.
/// </para>
/// <para>
/// Importes en dolares con el formato del original ($120, $119.97); las cantidades grandes con el formato de
/// cada idioma. Los nombres de marca y de programa (Travel Advantage, Lifestyle Ambassador, Biz Center,
/// Lifestyle Mall, Life Experiencer, Flex Traveller) no se traducen. Puntos de Lealtad y Pases de Invitado con
/// los mismos terminos que los recursos de los portales.
/// </para>
/// </remarks>
public static class TraduccionesInicialesDeProducto
{
    public sealed record Producto(string Id, string HashDelIngles, string Plantilla, IReadOnlyDictionary<string, string[]> Textos);

    // ── Plantillas: el HTML del original con {0}, {1}... donde va cada texto ────────────────────────────────

    private const string PlantillaElite =
        "<ul><li><div class=\"top-part\" style=\"display: flex; color: rgba(96, 96, 96, 1); font-size: 14px; font-style: normal; font-weight: 400\"><div class=\"wrap-text\"><div class=\"points-part\"><ul>" +
        "<li style=\"line-height: 20px\">{0}</li><li style=\"line-height: 20px\">{1}</li></ul></div></div>" +
        "<div class=\"wrap-img\" style=\"width: 120px; text-align: center\"><img src=\"https://www.mwrlife.com/images/travel-advg_elite.png\" alt=\"Travel Advantage Elite\" style=\"height: auto; max-width: 100%\" class=\"e-rte-image e-imginline\"></div></div></li>" +
        "<li><div class=\"check-part\" style=\"color: rgba(96, 96, 96, 1); font-size: 14px; font-style: normal; font-weight: 400\"><ul class=\"list-check\">" +
        "<li style=\"line-height: 20px\">{2}</li><li style=\"line-height: 20px\">{3}</li><li style=\"line-height: 20px\">{4}</li><li style=\"line-height: 20px\">{5}</li>" +
        "</ul></div></li></ul>";

    private const string PlantillaTurbo =
        "<div class=\"points-part\" style=\"color: rgba(96, 96, 96, 1); font-size: 14px; font-style: normal; font-weight: 400; background-color: rgba(247, 248, 245, 1)\"><ul><li style=\"line-height: 20px\">{0}</li></ul></div>" +
        "<div class=\"check-part travel-advantage-turbo\" style=\"color: rgba(96, 96, 96, 1); font-size: 14px; font-style: normal; font-weight: 400; background-color: rgba(247, 248, 245, 1)\"><ul class=\"list-check\">" +
        "<li style=\"line-height: 20px\"><b style=\"color: rgba(220, 110, 33, 1)\">{1}</b></li>" +
        "<li style=\"line-height: 20px\">{2}</li><li style=\"line-height: 20px\">{3}</li><li style=\"line-height: 20px\">{4}</li><li style=\"line-height: 20px\">{5}</li><li style=\"line-height: 20px\">{6}</li>" +
        "<li style=\"line-height: 20px; color: rgba(255, 0, 0, 1); font-weight: bold\">\U0001F525 {7}</li></ul></div>";

    private const string PlantillaAmbassador =
        "<p><span style=\"color: rgba(96, 96, 96, 1); font-size: 14px; font-style: normal; font-weight: 400\">{0}</span></p>";

    public static IReadOnlyList<Producto> Productos { get; } =
    [
        // Travel Advantage Guest Member (texto plano)
        new("00000001-prod-0000-0000-000000000001", "EAFCE7A8459561DA667ACF784AE434ECE215BBD09307F95CC3DA57D3E79164E1", "{0}",
            new Dictionary<string, string[]>
            {
                ["es"] = ["Acceso gratuito como invitado a la plataforma Travel Advantage. No otorga puntos de calificación. No genera comisiones. Para obtener todos los beneficios es necesario mejorar la membresía."],
                ["pt"] = ["Acesso gratuito como convidado à plataforma Travel Advantage. Não gera pontos de qualificação. Não gera comissões. É necessário fazer upgrade para obter todos os benefícios."],
                ["fr"] = ["Accès invité gratuit à la plateforme Travel Advantage. Aucun point de qualification. Aucune commission générée. Une mise à niveau est nécessaire pour profiter de tous les avantages."],
                ["de"] = ["Kostenloser Gastzugang zur Travel Advantage Plattform. Keine Qualifikationspunkte. Es werden keine Provisionen ausgelöst. Für alle Vorteile ist ein Upgrade erforderlich."],
                ["zh"] = ["免费以访客身份使用 Travel Advantage 平台。不获得资格积分，不产生佣金。需升级会员才能享受全部权益。"],
                ["it"] = ["Accesso ospite gratuito alla piattaforma Travel Advantage. Nessun punto di qualifica. Nessuna commissione generata. Per ottenere tutti i vantaggi è necessario un upgrade."],
                ["ko"] = ["Travel Advantage 플랫폼을 게스트로 무료 이용할 수 있습니다. 자격 포인트가 적립되지 않으며 커미션이 발생하지 않습니다. 모든 혜택을 받으려면 업그레이드가 필요합니다."],
                ["ka"] = ["Travel Advantage-ის პლატფორმაზე უფასო სტუმრის წვდომა. საკვალიფიკაციო ქულები არ ერიცხება. საკომისიოები არ წარმოიქმნება. ყველა უპირატესობის მისაღებად საჭიროა განახლება."],
            }),

        // Travel Advantage VIP
        new("00000002-prod-0000-0000-000000000002", "88B1E3531DDB9A995C07BADB15223AB996DA3227964B480D013E64C687B52084", "<p>{0}</p>",
            new Dictionary<string, string[]>
            {
                ["es"] = ["Membresía Travel Advantage de nivel inicial. Otorga 3 puntos de calificación por cada ciclo de facturación. Genera el Bono de Miembro VIP ($20) y todas las comisiones estándar de inscripción."],
                ["pt"] = ["Assinatura Travel Advantage de nível inicial. Gera 3 pontos de qualificação por ciclo de cobrança. Gera o Bônus de Membro VIP ($20) e todas as comissões padrão de inscrição."],
                ["fr"] = ["Abonnement Travel Advantage d'entrée de gamme. Rapporte 3 points de qualification par cycle de facturation. Déclenche le Bonus Membre VIP ($20) et toutes les commissions d'inscription standard."],
                ["de"] = ["Travel Advantage Einstiegsmitgliedschaft. Bringt 3 Qualifikationspunkte pro Abrechnungszyklus. Löst den VIP-Mitgliederbonus ($20) und alle üblichen Anmeldeprovisionen aus."],
                ["zh"] = ["Travel Advantage 入门级会员。每个计费周期获得 3 个资格积分。触发 VIP 会员奖金（$20）及所有标准注册佣金。"],
                ["it"] = ["Abbonamento Travel Advantage di livello base. Fa guadagnare 3 punti di qualifica per ciclo di fatturazione. Attiva il Bonus Membro VIP ($20) e tutte le commissioni di iscrizione standard."],
                ["ko"] = ["Travel Advantage 입문 멤버십입니다. 결제 주기마다 자격 포인트 3점이 적립됩니다. VIP 회원 보너스($20)와 모든 표준 가입 커미션이 발생합니다."],
                ["ka"] = ["Travel Advantage-ის საწყისი დონის წევრობა. ყოველ საბილინგო ციკლზე იძლევა 3 საკვალიფიკაციო ქულას. ააქტიურებს VIP წევრის ბონუსს ($20) და რეგისტრაციის ყველა სტანდარტულ საკომისიოს."],
            }),

        // Travel Advantage Elite
        new("00000003-prod-0000-0000-000000000003", "C122DE0EC53DD066340431330FDC59DCB90BE9FC0292F6F3BA79EE368D6F72A4", PlantillaElite,
            new Dictionary<string, string[]>
            {
                ["es"] = [
                    "Cuota única de activación de la membresía de $120",
                    "Cuota mensual de la membresía Elite de $119.97",
                    "Acceso a casi <b>2.000.000 de ofertas de viaje</b> de todo el mundo",
                    "<b>Acceso ilimitado</b> al Portal Travel Advantage™ y al Lifestyle Mall",
                    "<b>120 Puntos de Lealtad</b> al mes",
                    "<b>50 Pases de Invitado</b> al inscribirte y <b>20 Pases de Invitado GRATIS</b> al mes"],
                ["pt"] = [
                    "Taxa única de ativação da assinatura de $120",
                    "Mensalidade da assinatura Elite de $119.97",
                    "Acesso a quase <b>2.000.000 de ofertas de viagem</b> do mundo todo",
                    "<b>Acesso ilimitado</b> ao Portal Travel Advantage™ e ao Lifestyle Mall",
                    "<b>120 Pontos de Fidelidade</b> por mês",
                    "<b>50 Passes de Convidado</b> na inscrição e <b>20 Passes de Convidado GRÁTIS</b> por mês"],
                ["fr"] = [
                    "Frais d'activation unique de l'abonnement de $120",
                    "Abonnement Elite mensuel de $119.97",
                    "Accès à près de <b>2 000 000 d'offres de voyage</b> dans le monde entier",
                    "<b>Accès illimité</b> au portail Travel Advantage™ et au Lifestyle Mall",
                    "<b>120 Points de Fidélité</b> par mois",
                    "<b>50 Pass Invité</b> à l'inscription et <b>20 Pass Invité GRATUITS</b> par mois"],
                ["de"] = [
                    "Einmalige Aktivierungsgebühr der Mitgliedschaft von $120",
                    "Monatliche Elite-Mitgliedsgebühr von $119.97",
                    "Zugang zu fast <b>2.000.000 Reiseangeboten</b> aus aller Welt",
                    "<b>Unbegrenzter Zugang</b> zum Travel Advantage™ Portal und zur Lifestyle Mall",
                    "<b>120 Treuepunkte</b> pro Monat",
                    "<b>50 Gastpässe</b> bei der Anmeldung und <b>20 KOSTENLOSE Gastpässe</b> pro Monat"],
                ["zh"] = [
                    "一次性会员激活费 $120",
                    "Elite 会员月费 $119.97",
                    "畅享全球近 <b>200 万个旅行优惠</b>",
                    "<b>无限次访问</b> Travel Advantage™ 门户和 Lifestyle Mall",
                    "每月 <b>120 忠诚积分</b>",
                    "注册即得 <b>50 张访客通行证</b>，每月另得 <b>20 张免费访客通行证</b>"],
                ["it"] = [
                    "Quota una tantum di attivazione dell'abbonamento di $120",
                    "Quota mensile dell'abbonamento Elite di $119.97",
                    "Accesso a quasi <b>2.000.000 di offerte di viaggio</b> in tutto il mondo",
                    "<b>Accesso illimitato</b> al Portale Travel Advantage™ e al Lifestyle Mall",
                    "<b>120 Punti Fedeltà</b> al mese",
                    "<b>50 Pass Ospite</b> all'iscrizione e <b>20 Pass Ospite GRATUITI</b> al mese"],
                ["ko"] = [
                    "1회 멤버십 활성화 비용 $120",
                    "Elite 멤버십 월 회비 $119.97",
                    "전 세계 약 <b>200만 개의 여행 특가</b> 이용",
                    "Travel Advantage™ 포털 및 Lifestyle Mall <b>무제한 이용</b>",
                    "매월 <b>적립 포인트 120점</b>",
                    "가입 시 <b>게스트 패스 50장</b>, 매월 <b>무료 게스트 패스 20장</b>"],
                ["ka"] = [
                    "წევრობის ერთჯერადი აქტივაციის საფასური $120",
                    "Elite წევრობის ყოველთვიური საფასური $119.97",
                    "წვდომა მსოფლიოს თითქმის <b>2 000 000 სამოგზაურო შეთავაზებაზე</b>",
                    "<b>შეუზღუდავი წვდომა</b> Travel Advantage™ პორტალსა და Lifestyle Mall-ზე",
                    "თვეში <b>120 ლოიალურობის ქულა</b>",
                    "რეგისტრაციისას <b>50 სტუმრის ბილეთი</b> და ყოველთვიურად <b>20 უფასო სტუმრის ბილეთი</b>"],
            }),

        // Travel Advantage Turbo
        new("00000004-prod-0000-0000-000000000004", "64CD305F8011249F2288D69913A149F44FD245866AC426ABD356063215638169", PlantillaTurbo,
            new Dictionary<string, string[]>
            {
                ["es"] = [
                    "Obtén beneficios de viaje de por vida con nuestra MEJORA TURBO especial",
                    "Puntos de Lealtad dobles cada mes",
                    "Gana al instante <b>250 Puntos de Lealtad</b> adicionales",
                    "Agrega <b>1.500 Pases de Invitado</b> a tu cuenta",
                    "Accede a <b>ofertas de hotel exclusivas para miembros Turbo</b>",
                    "Aplica hasta <b>100 Puntos de Lealtad</b> para un segundo huésped en las reservas de Life Experiencer",
                    "Disfruta de la opción <b>Flex Traveller</b> cada 6 meses",
                    "Oferta por tiempo limitado: únete a Turbo hoy y disfruta de 2 meses de acceso GRATIS"],
                ["pt"] = [
                    "Desbloqueie uma vida inteira de benefícios de viagem com o nosso UPGRADE TURBO especial",
                    "Pontos de Fidelidade em dobro todo mês",
                    "Ganhe na hora mais <b>250 Pontos de Fidelidade</b>",
                    "Adicione <b>1.500 Passes de Convidado</b> à sua conta",
                    "Acesse <b>ofertas de hotéis exclusivas para membros Turbo</b>",
                    "Use até <b>100 Pontos de Fidelidade</b> para um segundo hóspede nas reservas Life Experiencer",
                    "Aproveite a opção <b>Flex Traveller</b> a cada 6 meses",
                    "Oferta por tempo limitado: entre no Turbo hoje e ganhe 2 meses de acesso GRÁTIS"],
                ["fr"] = [
                    "Profitez d'avantages voyage à vie avec notre MISE À NIVEAU TURBO spéciale",
                    "Points de Fidélité doublés chaque mois",
                    "Gagnez instantanément <b>250 Points de Fidélité</b> supplémentaires",
                    "Ajoutez <b>1 500 Pass Invité</b> à votre compte",
                    "Accédez à des <b>offres d'hôtel exclusives aux membres Turbo</b>",
                    "Utilisez jusqu'à <b>100 Points de Fidélité</b> pour un second voyageur sur les réservations Life Experiencer",
                    "Profitez de l'option <b>Flex Traveller</b> tous les 6 mois",
                    "Offre à durée limitée : rejoignez Turbo dès aujourd'hui et profitez de 2 mois d'accès GRATUITS"],
                ["de"] = [
                    "Sichern Sie sich lebenslange Reisevorteile mit unserem speziellen TURBO-UPGRADE",
                    "Doppelte Treuepunkte jeden Monat",
                    "Erhalten Sie sofort zusätzlich <b>250 Treuepunkte</b>",
                    "Fügen Sie Ihrem Konto <b>1.500 Gastpässe</b> hinzu",
                    "Zugang zu <b>exklusiven Hotelangeboten für Turbo-Mitglieder</b>",
                    "Setzen Sie bis zu <b>100 Treuepunkte</b> für einen zweiten Gast bei Life-Experiencer-Buchungen ein",
                    "Nutzen Sie alle 6 Monate die Option <b>Flex Traveller</b>",
                    "Zeitlich begrenztes Angebot: Werden Sie noch heute Turbo-Mitglied und erhalten Sie 2 Monate Zugang GRATIS"],
                ["zh"] = [
                    "通过我们特别的 TURBO 升级，享受终身旅行权益",
                    "每月双倍忠诚积分",
                    "立即额外获得 <b>250 忠诚积分</b>",
                    "为您的账户增加 <b>1,500 张访客通行证</b>",
                    "享受 <b>Turbo 会员专属酒店优惠</b>",
                    "在 Life Experiencer 预订中，可为第二位客人使用最多 <b>100 忠诚积分</b>",
                    "每 6 个月享受一次 <b>Flex Traveller</b> 选项",
                    "限时优惠：今天加入 Turbo，免费享受 2 个月使用权"],
                ["it"] = [
                    "Ottieni vantaggi di viaggio per tutta la vita con il nostro speciale UPGRADE TURBO",
                    "Punti Fedeltà doppi ogni mese",
                    "Guadagna subito altri <b>250 Punti Fedeltà</b>",
                    "Aggiungi <b>1.500 Pass Ospite</b> al tuo account",
                    "Accedi a <b>offerte alberghiere esclusive per i membri Turbo</b>",
                    "Usa fino a <b>100 Punti Fedeltà</b> per un secondo ospite nelle prenotazioni Life Experiencer",
                    "Approfitta dell'opzione <b>Flex Traveller</b> ogni 6 mesi",
                    "Offerta a tempo limitato: entra in Turbo oggi e ottieni 2 mesi di accesso GRATIS"],
                ["ko"] = [
                    "특별한 TURBO 업그레이드로 평생 여행 혜택을 누리세요",
                    "매월 적립 포인트 2배",
                    "즉시 <b>적립 포인트 250점</b> 추가 적립",
                    "계정에 <b>게스트 패스 1,500장</b> 추가",
                    "<b>Turbo 회원 전용 호텔 특가</b> 이용",
                    "Life Experiencer 예약 시 동반 1인에게 최대 <b>적립 포인트 100점</b> 사용",
                    "6개월마다 <b>Flex Traveller</b> 옵션 이용",
                    "기간 한정 혜택: 오늘 Turbo에 가입하고 2개월 무료 이용을 누리세요"],
                ["ka"] = [
                    "მიიღეთ სამოგზაურო უპირატესობები მთელი ცხოვრების მანძილზე ჩვენი სპეციალური TURBO განახლებით",
                    "ორმაგი ლოიალურობის ქულები ყოველთვიურად",
                    "მყისიერად მიიღეთ დამატებით <b>250 ლოიალურობის ქულა</b>",
                    "დაამატეთ <b>1 500 სტუმრის ბილეთი</b> თქვენს ანგარიშს",
                    "წვდომა <b>Turbo წევრებისთვის ექსკლუზიურ სასტუმროს შეთავაზებებზე</b>",
                    "გამოიყენეთ <b>100 ლოიალურობის ქულამდე</b> მეორე სტუმრისთვის Life Experiencer-ის ჯავშნებზე",
                    "ისარგებლეთ <b>Flex Traveller</b> ვარიანტით ყოველ 6 თვეში",
                    "შეზღუდული დროის შეთავაზება: შეუერთდით Turbo-ს დღესვე და მიიღეთ 2 თვის უფასო წვდომა"],
            }),

        // Lifestyle Ambassador (la cuota de alta del ambassador)
        new("00000005-prod-0000-0000-000000000005", "9DC19CC58C486B25C6866AB4D363D270362A8B054D521E6E225838C0690BD205", PlantillaAmbassador,
            new Dictionary<string, string[]>
            {
                ["es"] = ["Elijo inscribirme como Lifestyle Ambassador por $99 para promover las membresías y la oportunidad de negocio de MWR Life. Podré ganar comisiones por mis ventas personales y por las ventas de mi equipo. Tendré acceso al Biz Center, que incluye capacitación, herramientas de marketing y reportes. Se aplicará una renovación anual de $99."],
                ["pt"] = ["Escolho me inscrever como Lifestyle Ambassador por $99 para promover as assinaturas e a oportunidade de negócio da MWR Life. Poderei ganhar comissões pelas minhas vendas pessoais e pelas vendas da minha equipe. Terei acesso ao Biz Center, que inclui treinamentos, ferramentas de marketing e relatórios. Será cobrada uma renovação anual de $99."],
                ["fr"] = ["Je choisis de m'inscrire en tant que Lifestyle Ambassador pour $99 afin de promouvoir les abonnements et l'opportunité d'affaires de MWR Life. Je pourrai gagner des commissions sur mes ventes personnelles et sur les ventes de mon équipe. J'aurai accès au Biz Center, qui comprend des formations, des outils marketing et des rapports. Un renouvellement de $99 sera appliqué chaque année."],
                ["de"] = ["Ich entscheide mich, mich für $99 als Lifestyle Ambassador anzumelden, um die Mitgliedschaften und die Geschäftsmöglichkeit von MWR Life zu bewerben. Ich kann Provisionen aus meinen persönlichen Verkäufen und den Verkäufen meines Teams verdienen. Ich erhalte Zugang zum Biz Center mit Schulungen, Marketing-Tools und Berichten. Jährlich wird eine Verlängerungsgebühr von $99 berechnet."],
                ["zh"] = ["我选择以 $99 注册成为 Lifestyle Ambassador，推广 MWR Life 会员及商业机会。我可以从个人销售和团队销售中赚取佣金。我将可以使用 Biz Center，其中包含培训、营销工具和报告。每年将收取 $99 的续费。"],
                ["it"] = ["Scelgo di iscrivermi come Lifestyle Ambassador per $99 per promuovere gli abbonamenti e l'opportunità di business di MWR Life. Potrò guadagnare commissioni sulle mie vendite personali e su quelle del mio team. Avrò accesso al Biz Center, che contiene formazione, strumenti di marketing e report. Ogni anno verrà applicato un rinnovo di $99."],
                ["ko"] = ["저는 MWR Life 멤버십과 사업 기회를 홍보하기 위해 $99에 Lifestyle Ambassador로 가입합니다. 개인 판매와 팀 판매로 커미션을 받을 수 있습니다. 교육, 마케팅 도구, 보고서가 있는 Biz Center를 이용할 수 있습니다. 매년 $99의 갱신 비용이 청구됩니다."],
                ["ka"] = ["ვირჩევ Lifestyle Ambassador-ად რეგისტრაციას $99-ად, რათა ვაპოპულარიზო MWR Life-ის წევრობები და ბიზნეს შესაძლებლობა. შევძლებ საკომისიოების მიღებას ჩემი პირადი და გუნდური გაყიდვებიდან. მექნება წვდომა Biz Center-ზე, სადაც არის ტრენინგები, მარკეტინგის ინსტრუმენტები და ანგარიშები. ყოველწლიურად დაირიცხება $99-ის განახლების საფასური."],
            }),

        // Monthly Subscription (texto plano)
        new("00000006-prod-0000-0000-000000000006", "DFB3E92DF59958084CC755A89258A940C297359947C53F7F9EDECF35E3D15607", "{0}",
            new Dictionary<string, string[]>
            {
                ["es"] = ["Te estás inscribiendo como Lifestyle Ambassador por $99. Esto te permite promover las membresías de MWR Life, ganar comisiones por ventas y acceder al Biz Center con capacitación, herramientas y reportes. Se aplica una renovación anual de $99."],
                ["pt"] = ["Você está se inscrevendo como Lifestyle Ambassador por $99. Isso permite promover as assinaturas da MWR Life, ganhar comissões pelas vendas e acessar o Biz Center com treinamentos, ferramentas e relatórios. Aplica-se uma renovação anual de $99."],
                ["fr"] = ["Vous vous inscrivez en tant que Lifestyle Ambassador pour $99. Cela vous permet de promouvoir les abonnements MWR Life, de gagner des commissions sur les ventes et d'accéder au Biz Center avec des formations, des outils et des rapports. Un renouvellement de $99 s'applique chaque année."],
                ["de"] = ["Sie melden sich für $99 als Lifestyle Ambassador an. Damit können Sie MWR Life Mitgliedschaften bewerben, Provisionen aus Verkäufen verdienen und das Biz Center mit Schulungen, Tools und Berichten nutzen. Jährlich fällt eine Verlängerung von $99 an."],
                ["zh"] = ["您正在以 $99 注册成为 Lifestyle Ambassador。您可以推广 MWR Life 会员、从销售中赚取佣金，并使用包含培训、工具和报告的 Biz Center。每年需续费 $99。"],
                ["it"] = ["Ti stai iscrivendo come Lifestyle Ambassador per $99. Questo ti permette di promuovere gli abbonamenti MWR Life, guadagnare commissioni sulle vendite e accedere al Biz Center con formazione, strumenti e report. Ogni anno si applica un rinnovo di $99."],
                ["ko"] = ["$99에 Lifestyle Ambassador로 가입하고 있습니다. MWR Life 멤버십을 홍보하고, 판매로 커미션을 받고, 교육·도구·보고서가 있는 Biz Center를 이용할 수 있습니다. 매년 $99의 갱신 비용이 적용됩니다."],
                ["ka"] = ["თქვენ რეგისტრირდებით Lifestyle Ambassador-ად $99-ად. ეს საშუალებას გაძლევთ, გაავრცელოთ MWR Life-ის წევრობები, მიიღოთ საკომისიოები გაყიდვებიდან და ისარგებლოთ Biz Center-ით, სადაც არის ტრენინგები, ინსტრუმენტები და ანგარიშები. ყოველწლიურად მოქმედებს $99-ის განახლება."],
            }),
    ];

    /// <summary>La descripcion traducida: la plantilla con cada texto en su lugar.</summary>
    public static string Html(Producto p, string idioma)
    {
        var textos = p.Textos[idioma];
        var html = p.Plantilla;
        for (var i = 0; i < textos.Length; i++) html = html.Replace("{" + i + "}", textos[i]);
        return html;
    }

    /// <summary>SHA-256 en hexadecimal (mayusculas) del texto como nvarchar (UTF-16LE), igual que HASHBYTES en SQL Server.</summary>
    public static string Hash(string descripcion) => Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(descripcion)));

    /// <summary>
    /// El SQL de la migracion: una sentencia por (producto, idioma) que inserta solo si el producto existe, su
    /// descripcion en ingles es la traducida (hash) y ese idioma aun no tiene fila.
    /// </summary>
    public static string Sql()
    {
        var sb = new StringBuilder();
        foreach (var p in Productos)
        {
            foreach (var idioma in p.Textos.Keys)
            {
                sb.Append("INSERT INTO [ProductTranslations] ([ProductId], [LanguageCode], [Description], [CreationDate], [CreatedBy], [LastUpdateDate], [LastUpdateBy])\n")
                  .Append("SELECT p.[Id], N'").Append(idioma).Append("', N'").Append(Html(p, idioma).Replace("'", "''"))
                  .Append("', ").Append(AhoraEnNuevaYork).Append(", N'migracion', ").Append(AhoraEnNuevaYork).Append(", N'migracion'\n")
                  .Append("FROM [Products] p WHERE p.[Id] = N'").Append(p.Id).Append("'\n")
                  .Append("  AND HASHBYTES('SHA2_256', p.[Description]) = 0x").Append(p.HashDelIngles).Append('\n')
                  .Append("  AND NOT EXISTS (SELECT 1 FROM [ProductTranslations] t WHERE t.[ProductId] = p.[Id] AND t.[LanguageCode] = N'").Append(idioma).Append("');\n");
            }
        }
        return sb.ToString();
    }

    /// <summary>Hora de Nueva York en SQL Server (todas las fechas del sistema van en hora NY, no la del servidor).</summary>
    private const string AhoraEnNuevaYork = "CAST(SYSDATETIMEOFFSET() AT TIME ZONE 'Eastern Standard Time' AS datetime2)";

    public static void Aplicar(MigrationBuilder mb) => mb.Sql(Sql());
}
