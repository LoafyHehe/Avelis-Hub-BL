namespace AvelisHubBL.Core;

internal static class HubLocale
{
    internal static readonly string[] LanguageNames = { "English", "Español", "Français", "Deutsch", "Português" };
    internal static readonly string[] LanguageTags = { "EN", "ES", "FR", "DE", "PT" };

    private static readonly string[] WelcomeGreetings =
    {
        "Welcome to Avelis Hub BL · Wrist Command",
        "Bienvenido a Avelis Hub BL · Control de Muñeca",
        "Bienvenue dans Avelis Hub BL · Contrôle Poignet",
        "Willkommen bei Avelis Hub BL · Handgelenk-Menü",
        "Bem-vindo ao Avelis Hub BL · Controle de Pulso"
    };

    private static readonly string[] IntroTitles =
    {
        "Initialize Wrist Interface",
        "Configurar Interfaz de Muñeca",
        "Initialiser l'Interface Poignet",
        "Handgelenk-Interface Einrichten",
        "Inicializar Interface de Pulso"
    };

    private static readonly string[] IntroStep1Prompts =
    {
        "Step 1 of 2 · Choose your language",
        "Paso 1 de 2 · Elige tu idioma",
        "Étape 1 sur 2 · Choisissez votre langue",
        "Schritt 1 von 2 · Sprache wählen",
        "Passo 1 de 2 · Escolha seu idioma"
    };

    private static readonly string[] IntroStep2Prompts =
    {
        "Step 2 of 2 · Dominant hand & wrist anchor",
        "Paso 2 de 2 · Mano dominante y anclaje",
        "Étape 2 sur 2 · Main dominante et ancrage",
        "Schritt 2 von 2 · Dominante Hand & Anker",
        "Passo 2 de 2 · Mão dominante e âncora"
    };

    private static readonly string[] RightHandTitles =
    {
        "Right-Handed", "Diestro", "Droitier", "Rechtshänder", "Destro"
    };

    private static readonly string[] LeftHandTitles =
    {
        "Left-Handed", "Zurdo", "Gaucher", "Linkshänder", "Canhoto"
    };

    private static readonly string[] RightHandDetails =
    {
        "Left Wrist menu · Right Trigger",
        "Menú Muñeca Izq. · Gatillo Der.",
        "Menu Poignet G. · Gâchette D.",
        "Linkes Handgelenk · Rechter Trigger",
        "Pulso Esq. · Gatilho Dir."
    };

    private static readonly string[] LeftHandDetails =
    {
        "Right Wrist menu · Left Trigger",
        "Menú Muñeca Der. · Gatillo Izq.",
        "Menu Poignet D. · Gâchette G.",
        "Rechtes Handgelenk · Linker Trigger",
        "Pulso Dir. · Gatilho Esq."
    };

    private static readonly string[] ContinueLabels = { "Continue ›", "Continuar ›", "Continuer ›", "Weiter ›", "Continuar ›" };
    private static readonly string[] BackLabels = { "‹ Back", "‹ Atrás", "‹ Retour", "‹ Zurück", "‹ Voltar" };
    private static readonly string[] LaunchLabels = { "Enter Hub ›", "Entrar ›", "Ouvrir ›", "Starten ›", "Entrar ›" };
    private static readonly string[] SkipLabels = { "Skip", "Omitir", "Passer", "Überspringen", "Pular" };
    private static readonly string[] ReadyLabels =
    {
        "Wrist Matrix Calibrated · Ready",
        "Muñeca Calibrada · Listo",
        "Poignet Calibré · Prêt",
        "Handgelenk Kalibriert · Bereit",
        "Pulso Calibrado · Pronto"
    };

    internal static readonly string[] EspThemeNames = { "Cyan", "Sapphire", "Crimson", "Emerald", "Amber" };

    private static readonly string[][] SectionTitles =
    {
        new[] { "Player", "Weapons", "Spawning", "Movement", "World", "NPCs", "Visuals", "Fusion Ops", "Settings" },
        new[] { "Jugador", "Armas", "Generador", "Movimiento", "Mundo", "NPCs", "Visuales", "Fusion Ops", "Ajustes" },
        new[] { "Joueur", "Armes", "Création", "Mouvement", "Monde", "PNJ", "Visuels", "Fusion Ops", "Paramètres" },
        new[] { "Spieler", "Waffen", "Spawnen", "Bewegung", "Welt", "NPCs", "Visuals", "Fusion Ops", "Einstell." },
        new[] { "Jogador", "Armas", "Criar", "Movimento", "Mundo", "NPCs", "Visuais", "Fusion Ops", "Config." }
    };

    private static readonly string[][] SectionDescriptions =
    {
        new[]
        {
            "God mode, rig recovery, stats, avatar swapper and height",
            "Fusion-safe ammo reserves, ballistics and weapon inspector",
            "Solo & Fusion asset spawning, favorites and paced bursts",
            "Flight, noclip, aim teleport and saved position checkpoints",
            "Level switcher, prop physics and nearby cleanup",
            "Browse tagged NPC crates; manage this hub's spawns",
            "Quest-optimized ESP: chams, boxes, HP, tools & distance",
            "Lobby status, compatibility checks, attribution and moderation",
            "Language, wrist anchor, handedness and saved defaults"
        },
        new[]
        {
            "Modo Dios, ragdoll, desatasco, fuerza, vitalidad y avatar",
            "Reservas seguras para Fusion, daño, cadencia e inspector",
            "Generación Solo y Fusion, favoritos y ráfagas pausadas",
            "Vuelo, noclip, teletransporte y punto de guardado",
            "Selector de nivel, objetos y limpieza cercana",
            "Explora NPCs y gestiona las apariciones del hub",
            "ESP optimizado: chams, cajas, vida, armas y distancia",
            "Estado del lobby, reglas de spawn, atribución y moderación",
            "Idioma, anclaje de muñeca, mano y guardado"
        },
        new[]
        {
            "Mode Dieu, ragdoll, mains débloquées, force et avatar",
            "Réserves sûres pour Fusion, dégâts, cadence et inspecteur",
            "Création Solo & Fusion, favoris et salves espacées",
            "Vol, noclip, téléportation et position enregistrée",
            "Changement de niveau, objets et nettoyage proche",
            "Parcourir les PNJ et gérer les apparitions",
            "ESP optimisé : chams, boîtes, vie, outils et distance",
            "État du salon, règles de spawn, attribution et modération",
            "Langue, poignet, main dominante et sauvegarde"
        },
        new[]
        {
            "God-Mode, Ragdoll, Hände lösen, Stärke, Vitalität & Avatar",
            "Fusion-sichere Munition, Schaden, Feuerrate & Inspektor",
            "Solo- & Fusion-Spawning, Favoriten & getaktete Bursts",
            "Flug, Noclip, Ziel-Teleport und gespeicherte Position",
            "Level-Wechsler, Prop-Kontrolle & Aufräumen",
            "NPC-Crates durchsuchen und Spawns verwalten",
            "Quest-optimiertes ESP: Chams, Boxen, HP, Tools & Distanz",
            "Lobby-Status, Spawn-Regeln, Zuordnung & Moderation",
            "Sprache, Handgelenk, Händigkeit und Speicherstand"
        },
        new[]
        {
            "Modo Deus, ragdoll, soltar mãos, força, vitalidade e avatar",
            "Munição segura no Fusion, dano, cadência e inspetor",
            "Spawn Solo e Fusion, favoritos e rajadas espaçadas",
            "Voo, noclip, teleporte e posição salva",
            "Troca de mapa, objetos e limpeza próxima",
            "Explorar crates de NPCs e gerenciar spawns",
            "ESP otimizado: chams, caixas, vida, itens e distância",
            "Status do lobby, regras de spawn, atribuição e moderação",
            "Idioma, âncora no pulso, mão e preferências"
        }
    };

    internal static string EspThemeName(HubSettings settings)
    {
        var idx = Math.Clamp((int)MathF.Round(settings.EspTheme.Value), 0, EspThemeNames.Length - 1);
        return EspThemeNames[idx];
    }

    internal static int Clamp(HubSettings settings) => Math.Clamp((int)MathF.Round(settings.Language.Value), 0, LanguageNames.Length - 1);
    internal static string LangName(HubSettings settings) => LanguageNames[Clamp(settings)];
    internal static string Welcome(int lang) => WelcomeGreetings[Math.Clamp(lang, 0, WelcomeGreetings.Length - 1)];
    internal static string IntroTitle(int lang) => IntroTitles[Math.Clamp(lang, 0, IntroTitles.Length - 1)];
    internal static string Step1Prompt(int lang) => IntroStep1Prompts[Math.Clamp(lang, 0, IntroStep1Prompts.Length - 1)];
    internal static string Step2Prompt(int lang) => IntroStep2Prompts[Math.Clamp(lang, 0, IntroStep2Prompts.Length - 1)];
    internal static string HandTitle(int lang, bool left) => left
        ? LeftHandTitles[Math.Clamp(lang, 0, LeftHandTitles.Length - 1)]
        : RightHandTitles[Math.Clamp(lang, 0, RightHandTitles.Length - 1)];
    internal static string HandDetail(int lang, bool left) => left
        ? LeftHandDetails[Math.Clamp(lang, 0, LeftHandDetails.Length - 1)]
        : RightHandDetails[Math.Clamp(lang, 0, RightHandDetails.Length - 1)];
    internal static string Continue(int lang) => ContinueLabels[Math.Clamp(lang, 0, ContinueLabels.Length - 1)];
    internal static string Back(int lang) => BackLabels[Math.Clamp(lang, 0, BackLabels.Length - 1)];
    internal static string Launch(int lang) => LaunchLabels[Math.Clamp(lang, 0, LaunchLabels.Length - 1)];
    internal static string Skip(int lang) => SkipLabels[Math.Clamp(lang, 0, SkipLabels.Length - 1)];
    internal static string Ready(int lang) => ReadyLabels[Math.Clamp(lang, 0, ReadyLabels.Length - 1)];

    internal static string SectionTitle(int lang, int index, string fallback)
    {
        var l = Math.Clamp(lang, 0, SectionTitles.Length - 1);
        return index >= 0 && index < SectionTitles[l].Length ? SectionTitles[l][index] : fallback;
    }

    internal static string SectionDesc(int lang, int index, string fallback)
    {
        var l = Math.Clamp(lang, 0, SectionDescriptions.Length - 1);
        return index >= 0 && index < SectionDescriptions[l].Length ? SectionDescriptions[l][index] : fallback;
    }

    internal static string WristLabel(HubSettings settings)
    {
        var mode = (int)MathF.Round(settings.WristAnchor.Value);
        return mode switch
        {
            1 => "Left Wrist",
            2 => "Right Wrist",
            _ => settings.LeftHanded.On ? "Auto (Right Wrist)" : "Auto (Left Wrist)"
        };
    }

    internal static string ControlHint(HubSettings settings)
    {
        var lang = Clamp(settings);
        var wrist = settings.WristAnchor.Value switch
        {
            1f => "L-Wrist",
            2f => "R-Wrist",
            _ => settings.LeftHanded.On ? "R-Wrist" : "L-Wrist"
        };
        var trigger = settings.LeftHanded.On ? "L-Trigger" : "R-Trigger";
        return lang switch
        {
            1 => $"X + Y cerrar · {wrist} · {trigger} elegir",
            2 => $"X + Y fermer · {wrist} · {trigger} choisir",
            3 => $"X + Y schließen · {wrist} · {trigger} wählen",
            4 => $"X + Y fechar · {wrist} · {trigger} selecionar",
            _ => $"X + Y to close · {wrist} · {trigger} to select"
        };
    }

    internal static string SearchTitle(int lang) => lang switch
    {
        1 => "Buscar en almacén",
        2 => "Rechercher",
        3 => "Warehouse suchen",
        4 => "Pesquisar",
        _ => "Search warehouse"
    };

    internal static string SearchHint(int lang, bool leftHanded)
    {
        var hand = leftHanded ? "left" : "right";
        var trig = leftHanded ? "Left Trigger" : "Right Trigger";
        return lang switch
        {
            1 => "Apunta con el puntero y presiona el gatillo para escribir.",
            2 => "Visez et appuyez sur la gâchette pour taper.",
            3 => "Mit dem Strahl zielen und Trigger zum Tippen ziehen.",
            4 => "Aponte com o laser e puxe o gatilho para digitar.",
            _ => $"Point with {hand} hand and pull {trig} to type."
        };
    }
}
