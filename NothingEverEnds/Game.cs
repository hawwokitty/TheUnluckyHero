using System.Text.Json;
using System.Text.Json.Serialization;

namespace TheUnluckyHero;

internal sealed class Game
{
    private const int RunLengthInCycles = 3;
    private const int ElixirCost = 15;
    private const int MaxElixirs = 1;
    private const int WeaponCost = 12;
    private const int BaseXpToLevel = 60;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };
    private readonly string _savePath;
    private SaveData _save;

    public Game()
    {
        var saveDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(saveDirectory))
            saveDirectory = AppContext.BaseDirectory;
        _savePath = Path.Combine(saveDirectory, "TheUnluckyHero", "save.json");
        _save = LoadSave();
        if (!File.Exists(_savePath))
            Save();
    }

    public void Run()
    {
        Console.Title = "The Unlucky Hero";
        while (true)
        {
            var options = new List<string>();
            if (_save.ActiveRun is not null)
            {
                options.Add("Resume run");
                options.Add("Start a new game");
                options.Add("Abandon current run");
            }
            else if (_save.GameCycle is null || _save.GameCycle.Completed)
            {
                options.Add("Start a new game");
            }
            else
            {
                options.Add("Try again");
                options.Add("Start a new game");
            }
            options.Add("Quit");

            var choice = SelectOption(
                "THE UNLUCKY HERO",
                ["Three seals. One way out.", "What returns is never quite the same."],
                options.ToArray());
            var selected = options[choice];
            if (selected == "Quit")
            {
                Save();
                return;
            }
            if (selected == "Abandon current run")
            {
                _save.ActiveRun = null;
                Save();
                ShowPanel("The road left behind", ["The unfinished road is left behind."], "Continue");
                continue;
            }
            if (selected == "Start a new game")
            {
                StartNewGame();
                PlayRun();
                continue;
            }
            if (selected == "Try again")
                StartRun();
            PlayRun();
        }
    }

    private void StartNewGame()
    {
        _save.GameCyclesStarted++;
        _save.GameCycle = new GameCycleData { Number = _save.GameCyclesStarted };
        StartRun();
    }

    private void StartRun()
    {
        if (_save.GameCycle is null || _save.GameCycle.Completed)
            throw new InvalidOperationException("A new game cycle must be started before starting a run.");
        _save.ActiveRun = new RunData
        {
            Player = new PlayerData(),
            Weapon = Weapons.Unarmed(),
            EncounterIndex = 0,
            Cycle = 0,
            Map = CreateLevelMap(0),
            Coins = 12
        };
        _save.RunsStarted++;
        Save();
        ShowPanel("The road begins", ["You set out with a worn blade and 12 coins."], "Continue");
    }

    private void PlayRun()
    {
        while (_save.ActiveRun is { } run)
        {
            if (run.Cycle >= RunLengthInCycles)
            {
                CompleteRun();
                return;
            }

            EnsureMapInitialized(run);
            if (run.CurrentEnemy is not null)
            {
                if (Fight(run))
                    return;
                if (!ReferenceEquals(_save.ActiveRun, run))
                    continue;
                continue;
            }

            run.Map ??= CreateLevelMap(run.Cycle);
            if (ExploreMap(run))
                return;
        }
    }

    private static void EnsureMapInitialized(RunData run)
    {
        var layout = GetLevelLayout(run.Cycle);
        if (run.Map is null)
        {
            run.Map = CreateLevelMap(run.Cycle);
            if (run.CurrentEnemy is { IsBoss: false } currentEnemy)
            {
                var firstMonster = run.Map.Monsters[0];
                currentEnemy.MapX = firstMonster.MapX;
                currentEnemy.MapY = firstMonster.MapY;
                run.Map.Monsters[0] = currentEnemy;
            }
            else if (run.CurrentEnemy is { IsBoss: true })
            {
                run.Map.ExitReached = true;
                var exit = FindMapTile(layout, '>')!.Value;
                run.Map.PlayerX = exit.X;
                run.Map.PlayerY = exit.Y;
            }
        }

        run.MerchantVisited = run.MerchantVisited || run.EncounterIndex > 2 || run.MerchantWeaponChosen;
        if (run.MerchantVisited)
            run.Map.MonstersDefeated = 2;
        EnsureMerchantData(run, layout);
    }

    private static void EnsureMerchantData(RunData run, string[] layout)
    {
        var map = run.Map!;
        var locations = FindMapTiles(layout, 'B');
        var exit = FindMapTile(layout, '>')
            ?? throw new InvalidOperationException($"Floor {run.Cycle + 1} map must contain a '>' exit tile.");
        if (locations.Count == 0)
            throw new InvalidOperationException($"Floor {run.Cycle + 1} map must contain at least one 'B' merchant tile.");

        var mainLocation = locations.MinBy(location => Math.Abs(location.X - exit.X) + Math.Abs(location.Y - exit.Y));
        foreach (var location in locations)
        {
            var merchant = map.Merchants.FirstOrDefault(item => item.X == location.X && item.Y == location.Y);
            if (merchant is null)
            {
                merchant = new MerchantData { X = location.X, Y = location.Y };
                map.Merchants.Add(merchant);
            }

            merchant.ElixirOnly = location != mainLocation;
            if (!merchant.ElixirOnly && run.MerchantVisited)
                merchant.Visited = true;
        }
    }

    private bool ExploreMap(RunData run)
    {
        while (ReferenceEquals(_save.ActiveRun, run) && run.Cycle < RunLengthInCycles)
        {
            if (run.CurrentEnemy is not null)
                return false;
            var currentMerchant = run.Map!.Merchants.FirstOrDefault(merchant =>
                !merchant.Visited && merchant.X == run.Map.PlayerX && merchant.Y == run.Map.PlayerY);
            if (currentMerchant is not null && InteractWithMerchant(run, currentMerchant))
                return true;
            DrawMap(run);
            if (Console.IsInputRedirected)
            {
                var command = Console.ReadLine();
                if (command is null || command.Equals("q", StringComparison.OrdinalIgnoreCase))
                {
                    Save();
                    return true;
                }
                var direction = command.Trim().ToLowerInvariant();
                if (direction is "i" or "inventory")
                {
                    UseItemMenu(run);
                }
                else if (direction is "w" or "up")
                {
                    if (MoveOnMap(run, 0, -1)) return true;
                }
                else if (direction is "s" or "down")
                {
                    if (MoveOnMap(run, 0, 1)) return true;
                }
                else if (direction is "a" or "left")
                {
                    if (MoveOnMap(run, -1, 0)) return true;
                }
                else if (direction is "d" or "right")
                {
                    if (MoveOnMap(run, 1, 0)) return true;
                }
                continue;
            }

            var key = Console.ReadKey(true).Key;
            if (key == ConsoleKey.I)
            {
                UseItemMenu(run);
                continue;
            }
            var shouldQuit = key switch
            {
                ConsoleKey.UpArrow => MoveOnMap(run, 0, -1),
                ConsoleKey.DownArrow => MoveOnMap(run, 0, 1),
                ConsoleKey.LeftArrow => MoveOnMap(run, -1, 0),
                ConsoleKey.RightArrow => MoveOnMap(run, 1, 0),
                ConsoleKey.Q => true,
                _ => false
            };
            if (shouldQuit)
            {
                Save();
                return true;
            }
        }
        return false;
    }

    private bool MoveOnMap(RunData run, int deltaX, int deltaY)
    {
        var map = run.Map!;
        var layout = GetLevelLayout(run.Cycle);
        var nextX = map.PlayerX + deltaX;
        var nextY = map.PlayerY + deltaY;
        if (nextY < 0 || nextY >= layout.Length || nextX < 0 || nextX >= layout[nextY].Length)
            return false;

        var tile = layout[nextY][nextX];
        if (IsWall(tile))
            return false;
        if (nextX == map.ExitX && nextY == map.ExitY)
        {
            if (_save.GameCycle!.BossSequence.Count <= run.Cycle)
            {
                ShowPanel("The sealed exit", ["Something waits beyond the threshold, but the road has not yet been chosen."], "Turn back");
                return false;
            }
            map.ExitReached = true;
            run.CurrentEnemy = CloneEnemy(_save.GameCycle.BossSequence[run.Cycle]);
            _save.PreviousBosses.Add(run.CurrentEnemy.Name);
            Save();
            return false;
        }

        var previousX = map.PlayerX;
        var previousY = map.PlayerY;
        var monster = map.Monsters.FirstOrDefault(item => item.MapX == nextX && item.MapY == nextY);
        if (monster is not null && monster.Hp > 0)
        {
            run.CurrentEnemy = monster;
            Save();
            return false;
        }

        map.PlayerX = nextX;
        map.PlayerY = nextY;
        if (monster is not null && monster.Hp <= 0 && InteractWithMapCorpse(run, monster, previousX, previousY))
            return false;

        var merchant = map.Merchants.FirstOrDefault(item => !item.Visited && item.X == nextX && item.Y == nextY);
        if (merchant is not null && InteractWithMerchant(run, merchant))
            return true;

        Save();
        return false;
    }

    private bool InteractWithMapCorpse(RunData run, EnemyData corpse, int previousX, int previousY)
    {
        var options = new List<string> { "Inspect remains" };
        if (!corpse.Resurrected && run.Elixirs > 0)
            options.Add("Use item");
        options.Add("Leave the remains");
        var choice = options[SelectOption(corpse.Name + " (X)",
            [corpse.Description, corpse.Resurrected ? "It has already been restored once." : "The body is still, but not wholly unfamiliar."],
            options.ToArray())];
        if (choice == "Inspect remains")
        {
            ShowPanel(corpse.Name, [corpse.Description, "Its fingers are curled around nothing."], "Return to map");
            return false;
        }
        if (choice == "Use item" && UseItemMenu(run, corpse))
        {
            run.Map!.PlayerX = previousX;
            run.Map.PlayerY = previousY;
            Save();
            return true;
        }
        return false;
    }

    private static void DrawMap(RunData run)
    {
        if (!Console.IsOutputRedirected)
            Console.Clear();
        Console.WriteLine($"HP: {run.Player.Hp}/{run.Player.MaxHp}    EXP: {run.Player.Xp}/{XpForNextLevel(run.Player.Level)}    LV: {run.Player.Level}");
        Console.WriteLine($"LEVEL {run.Cycle + 1} — MOVE WITH THE ARROW KEYS | Q: SAVE & QUIT");
        var layout = GetLevelLayout(run.Cycle);
        var mapWidth = layout.Max(row => row.Length);
        Console.WriteLine("+" + new string('-', mapWidth * 2 + 1) + "+");
        for (var y = 0; y < layout.Length; y++)
        {
            Console.Write("|");
            for (var x = 0; x < mapWidth; x++)
            {
                char symbol = ' ';
                if (x < layout[y].Length)
                {
                    if (run.Map!.PlayerX == x && run.Map.PlayerY == y)
                        symbol = '@';
                    else if (layout[y][x] == '>')
                        symbol = '>';
                    else if (layout[y][x] == 'B')
                    {
                        var merchant = run.Map.Merchants.FirstOrDefault(item => item.X == x && item.Y == y);
                        symbol = merchant is { Visited: false } ? 'B' : ' ';
                    }
                    else
                    {
                        var monster = run.Map.Monsters.FirstOrDefault(item => item.MapX == x && item.MapY == y);
                        symbol = monster is null ? layout[y][x] : monster.Hp > 0 ? 'M' : 'X';
                    }
                }
                Console.Write(symbol);
                Console.Write(' ');
            }
            Console.WriteLine("|");
        }
        Console.WriteLine("+" + new string('-', mapWidth * 2 + 1) + "+");
        Console.WriteLine("@ Start   M Monster   X Defeated   B Merchant   > Exit   # Wall   < Entrance (wall)   Blank: floor");
        Console.WriteLine("Arrow keys move. Walk onto X to inspect remains. I: use item. Q saves and quits.");
    }

    private static MapData CreateLevelMap(int cycle)
    {
        var layout = GetLevelLayout(cycle);
        var start = FindMapTile(layout, '@') ?? FindFirstWalkableTile(layout);
        var merchantLocations = FindMapTiles(layout, 'B');
        if (merchantLocations.Count == 0)
            throw new InvalidOperationException($"Floor {cycle + 1} map must contain at least one 'B' merchant tile.");
        var exit = FindMapTile(layout, '>')
            ?? throw new InvalidOperationException($"Floor {cycle + 1} map must contain a '>' exit tile.");
        var monsterLocations = FindMapTiles(layout, 'M');
        if (monsterLocations.Count != 2)
            throw new InvalidOperationException($"Floor {cycle + 1} map must contain exactly two 'M' monster tiles.");

        var reachable = GetReachableTiles(layout, start);
        if (!reachable.Contains(exit) || monsterLocations.Any(location => !reachable.Contains(location)) || merchantLocations.Any(location => !reachable.Contains(location)))
            throw new InvalidOperationException($"Every monster, merchant, and exit on floor {cycle + 1} must be reachable from the start.");
        var monsters = monsterLocations.Select((location, index) =>
        {
            var monster = MakeMonster(cycle, index);
            monster.MapX = location.X;
            monster.MapY = location.Y;
            return monster;
        }).ToList();

        return new MapData
        {
            PlayerX = start.X,
            PlayerY = start.Y,
            MerchantX = merchantLocations[0].X,
            MerchantY = merchantLocations[0].Y,
            ExitX = exit.X,
            ExitY = exit.Y,
            Monsters = monsters
        };
    }

    private static (int X, int Y)? FindMapTile(string[] layout, char tile)
    {
        for (var y = 0; y < layout.Length; y++)
        for (var x = 0; x < layout[y].Length; x++)
            if (layout[y][x] == tile)
                return (x, y);
        return null;
    }

    private static List<(int X, int Y)> FindMapTiles(string[] layout, char tile)
    {
        var locations = new List<(int X, int Y)>();
        for (var y = 0; y < layout.Length; y++)
        for (var x = 0; x < layout[y].Length; x++)
            if (layout[y][x] == tile)
                locations.Add((x, y));
        return locations;
    }

    private static HashSet<(int X, int Y)> GetReachableTiles(string[] layout, (int X, int Y) start)
    {
        var reachable = new HashSet<(int X, int Y)> { start };
        var pending = new Queue<(int X, int Y)>();
        pending.Enqueue(start);
        var directions = new (int X, int Y)[] { (0, -1), (0, 1), (-1, 0), (1, 0) };

        while (pending.TryDequeue(out var position))
        {
            foreach (var direction in directions)
            {
                var next = (X: position.X + direction.X, Y: position.Y + direction.Y);
                if (next.Y < 0 || next.Y >= layout.Length || next.X < 0 || next.X >= layout[next.Y].Length)
                    continue;
                if (IsWall(layout[next.Y][next.X]) || !reachable.Add(next))
                    continue;
                pending.Enqueue(next);
            }
        }
        return reachable;
    }

    private static bool IsWall(char tile) => tile is '#' or '<';

    private static (int X, int Y) FindFirstWalkableTile(string[] layout)
    {
        for (var y = 0; y < layout.Length; y++)
        for (var x = 0; x < layout[y].Length; x++)
            if (layout[y][x] == ' ')
                return (x, y);
        throw new InvalidOperationException("Each floor map must contain an '@' start tile or at least one walkable floor tile.");
    }

    private static string[] GetLevelLayout(int cycle) =>
        cycle >= 0 && cycle < LevelMaps.Length
            ? LevelMaps[cycle]
            : throw new ArgumentOutOfRangeException(nameof(cycle), "There are only three floors.");

    private static readonly string[][] LevelMaps =
    [
        [
            "####################",
            "<    M#            #",
            "### ### #  ####  # #",
            "#   #   #  M  #  # #",
            "# ###   ##### #  ###",
            "#             #  B >",
            "####################"
        ],
        [
            "####################",
            "<           #     M#",
            "# #####   # # #### #",
            "#     # M # #    # #",
            "####  ### # #### #B#",
            "#B        #      # >",
            "####################"
        ],
        [
            "####################",
            "<       #     M    #",
            "# ##### # ###### # #",
            "#  B  # #      # # #",
            "# ### # #### # # ###",
            "#     M        # B >",
            "####################"
        ]
    ];

    private bool Fight(RunData run)
    {
        var enemy = run.CurrentEnemy!;
        var message = "Choose your next move.";
        while (enemy.Hp > 0 && run.Player.Hp > 0)
        {
            var body = new[]
            {
                $"You face {(enemy.IsBoss ? "the boss " : "")}{enemy.Name}.",
                enemy.Description,
                "",
                $"HP {run.Player.Hp}/{run.Player.MaxHp}    EXP {run.Player.Xp}/{XpForNextLevel(run.Player.Level)}    LV {run.Player.Level}",
                $"{enemy.Name} HP {enemy.Hp}/{enemy.MaxHp}",
                enemy.IsBoss ? BossStateLine(enemy) : "",
                $"Weapon: {run.Weapon.Name} | {run.Weapon.AbilityName}: {run.Weapon.AbilityDescription}",
                "",
                message
            };
            var choice = SelectOption("ENCOUNTER", body,
                $"HP: {run.Player.Hp}/{run.Player.MaxHp}    EXP: {run.Player.Xp}/{XpForNextLevel(run.Player.Level)}",
                $"{enemy.Name} HP: {enemy.Hp}/{enemy.MaxHp}",
                "Attack", run.Weapon.AbilityName, "Guard", "Inspect enemy", "Inventory", "Use item", "Save & quit");
            if (choice == 6)
            {
                Save();
                return true;
            }
            if (choice == 3)
            {
                var details = new List<string> { enemy.Description };
                if (enemy.IsBoss)
                    details.Add(BossStateLine(enemy));
                ShowPanel(enemy.Name, details, "Back to encounter");
                continue;
            }
            if (choice == 4)
            {
                ShowPanel("Inventory", InventoryLines(run), "Back to encounter");
                continue;
            }

            var usedItem = choice == 5 && UseItemMenu(run);
            if (choice == 5 && !usedItem)
                continue;

            var guarded = choice == 2;
            if (usedItem)
            {
                message = "You drink the Life elixir and feel your strength return.";
            }
            else if (guarded)
            {
                message = "You brace for the next blow.";
            }
            else
            {
                var usingAbility = choice == 1;
                var damage = PlayerDamage(run, enemy, usingAbility);
                enemy.CoreExposed = false;
                var effect = damage > 0 ? ApplyWeaponEffects(run.Weapon, enemy, usingAbility) : "The attack cannot reach it.";
                enemy.Hp = Math.Max(0, enemy.Hp - damage);
                message = usingAbility
                    ? $"{run.Weapon.AbilityName} deals {damage} damage. {effect}"
                    : $"You strike for {damage} damage. {effect}";
            }

            if (enemy.Hp <= 0)
                return DefeatEnemy(run, enemy);

            if (TickEnemyStatuses(enemy))
                return DefeatEnemy(run, enemy);
            if (enemy.Mechanic == BossMechanic.BurrowingHorror && enemy.MechanicTurn == 2)
            {
                message += " The Burrowing Horror is underground and cannot attack.";
                AdvanceBossMechanic(enemy);
                Save();
                continue;
            }
            if (enemy.Mechanic == BossMechanic.SkyTerror && enemy.MechanicTurn != 2)
            {
                message += " Sky Terror circles overhead; its strike cannot reach you.";
                AdvanceBossMechanic(enemy);
                Save();
                continue;
            }
            if (enemy.Staggered)
            {
                enemy.Staggered = false;
                message += $" {enemy.Name} loses its turn to the impact.";
                AdvanceBossMechanic(enemy);
                Save();
                continue;
            }
            var incoming = enemy.Attack - (enemy.SlowTurns > 0 ? 2 : 0);
            incoming = Math.Max(1, incoming);
            var damageTaken = guarded ? Math.Max(1, incoming / 3) : incoming;
            run.Player.Hp = Math.Max(0, run.Player.Hp - damageTaken);
            message += guarded
                ? $" Your guard absorbs most of it; you lose {damageTaken} HP."
                : $" {enemy.Name} hits you for {damageTaken} damage.";
            if (enemy.SlowTurns > 0)
                enemy.SlowTurns--;
            AdvanceBossMechanic(enemy);
            if (run.Player.Hp <= 0)
            {
                HandleDeath(run);
                return false;
            }
            Save();
        }
        return false;
    }

    private bool InteractWithMerchant(RunData run, MerchantData merchant)
    {
        var shouldQuit = merchant.ElixirOnly
            ? VisitElixirMerchant(run, merchant)
            : VisitMerchant(run);
        merchant.Visited = true;
        if (!merchant.ElixirOnly)
            run.MerchantVisited = true;
        Save();
        return shouldQuit;
    }

    private bool VisitElixirMerchant(RunData run, MerchantData merchant)
    {
        var message = run.Elixirs >= MaxElixirs
            ? "Your belt already holds a Life elixir."
            : "“One small bottle. One more chance.”";
        while (true)
        {
            var options = new List<string>();
            if (!merchant.ElixirPurchased && run.Elixirs < MaxElixirs)
                options.Add($"Buy 1 Life elixir ({ElixirCost}c)");
            options.Add("Leave merchant");
            options.Add("Save & quit");
            var selected = options[SelectOption("TRAVELING MERCHANT", [message, $"Coins: {run.Coins}    Life elixirs: {run.Elixirs}"], options.ToArray())];

            if (selected == "Save & quit")
            {
                Save();
                return true;
            }
            if (selected == "Leave merchant")
                return false;
            if (run.Elixirs >= MaxElixirs)
            {
                message = "Your belt already holds a Life elixir.";
                continue;
            }
            if (run.Coins < ElixirCost)
            {
                message = "You don't have enough coins for the Life elixir.";
                continue;
            }

            run.Coins -= ElixirCost;
            run.Elixirs++;
            merchant.ElixirPurchased = true;
            message = "The merchant places one Life elixir in your hand.";
            Save();
        }
    }

    private bool VisitMerchant(RunData run)
    {
        var offers = GetWeaponOffers(run.Cycle);
        var weaponChosen = run.MerchantWeaponChosen;
        var elixirBought = run.MerchantElixirBought;
        var isFirstBossChoiceForFloor = _save.GameCycle!.BossSequence.Count <= run.Cycle;
        var message = isFirstBossChoiceForFloor
            ? "“A choice made here tends to travel.”"
            : "“The road remembers what you carry.”";
        while (true)
        {
            var body = new List<string>
            {
                message,
                $"Coins: {run.Coins}    Life elixirs: {run.Elixirs}",
                ""
            };
            for (var i = 0; i < offers.Length; i++)
                body.Add($"{offers[i].Name} — {offers[i].Description} ({offers[i].DamageBonus} damage)");
            body.Add("Life elixir — “Even a lost soul can be restored to its former glory.”");

            var options = new List<string>();
            if (!weaponChosen)
            {
                options.Add($"Buy {offers[0].Name} ({WeaponCost}c)");
                options.Add($"Buy {offers[1].Name} ({WeaponCost}c)");
            }
            if (!elixirBought && run.Elixirs < MaxElixirs)
                options.Add($"Buy Life elixir ({ElixirCost}c)");
            options.Add("Inspect offers");
            options.Add("Inventory");
            options.Add("Use item");
            options.Add("Leave merchant");
            options.Add("Save & quit");

            var selected = options[SelectOption("MERCHANT", body, options.ToArray())];
            if (selected == "Save & quit")
            {
                Save();
                return true;
            }
            if (selected == "Leave merchant")
            {
                if (isFirstBossChoiceForFloor && !weaponChosen)
                {
                    message = "The merchant waits for your choice.";
                    continue;
                }
                break;
            }
            if (selected == "Inspect offers")
            {
                ShowPanel("Merchant's goods", [WeaponDetails(offers[0]), WeaponDetails(offers[1]), "Life elixir: Even a lost soul can be restored to its former glory."], "Back to merchant");
                continue;
            }
            if (selected == "Inventory")
            {
                ShowPanel("Inventory", InventoryLines(run), "Back to merchant");
                continue;
            }
            if (selected == "Use item")
            {
                UseItemMenu(run);
                continue;
            }
            if (selected.StartsWith("Buy ", StringComparison.Ordinal) && selected.Contains("Life elixir", StringComparison.Ordinal))
            {
                if (run.Elixirs >= MaxElixirs)
                    message = "Your belt already holds a Life elixir.";
                else if (run.Coins < ElixirCost)
                    message = "You don't have enough coins for the elixir.";
                else
                {
                    run.Coins -= ElixirCost;
                    run.Elixirs++;
                    elixirBought = true;
                    run.MerchantElixirBought = true;
                    message = "The merchant wraps the elixir in dark cloth. “Keep it close to what remains.”";
                    Save();
                }
                continue;
            }

            var weaponIndex = selected == $"Buy {offers[0].Name} ({WeaponCost}c)" ? 0 : 1;
            if (run.Coins < WeaponCost)
            {
                message = "You don't have enough coins for that weapon.";
                continue;
            }
            var weapon = offers[weaponIndex];
            run.Coins -= WeaponCost;
            run.Weapon = weapon;
            weaponChosen = true;
            run.MerchantWeaponChosen = true;
            if (isFirstBossChoiceForFloor)
            {
                LockBossForFloor(weapon, run.Cycle);
                isFirstBossChoiceForFloor = false;
            }
            _save.PreviousWeaponChoices.Add(weapon.Name);
            message = _save.GameCycle!.FirstWeaponName == weapon.Name
                ? $"You take the {weapon.Name}. Somewhere ahead, something answers."
                : $"You take the {weapon.Name}. The road ahead does not change.";
            Save();
        }
        Save();
        return false;
    }

    private bool DefeatEnemy(RunData run, EnemyData enemy)
    {
        var results = new List<string> { $"You defeated {enemy.Name}.", $"You gain {enemy.XpReward} XP and {enemy.CoinReward} coins." };
        run.Player.Xp += enemy.XpReward;
        run.Coins += enemy.CoinReward;
        if (enemy.WasResurrected)
        {
            _save.MechanicsDiscovered = true;
            if (Unlock("Second Chances"))
                results.Add("Achievement unlocked: Second Chances");
        }
        if (!enemy.IsBoss && Unlock("First Blood"))
            results.Add("Achievement unlocked: First Blood");
        while (run.Player.Xp >= XpForNextLevel(run.Player.Level))
        {
            run.Player.Xp -= XpForNextLevel(run.Player.Level);
            run.Player.Level++;
            run.Player.MaxHp += 12;
            run.Player.Attack += 2;
            run.Player.Hp = run.Player.MaxHp;
            results.Add($"Level up! You are now level {run.Player.Level}; your wounds close.");
        }
        ShowPanel("Victory", results, "Continue");
        run.CurrentEnemy = null;
        if (enemy.IsBoss)
        {
            if (run.Cycle + 1 < RunLengthInCycles)
            {
                run.Cycle++;
                run.Map = CreateLevelMap(run.Cycle);
                run.MerchantVisited = false;
                run.MerchantWeaponChosen = false;
                run.MerchantElixirBought = false;
            }
            else
            {
                run.Cycle = RunLengthInCycles;
            }
        }
        else
        {
            var mapEnemy = run.Map!.Monsters.First(monster => monster.Id == enemy.Id);
            mapEnemy.Hp = 0;
            if (!enemy.Resurrected)
                run.Map.MonstersDefeated++;
            if (!run.Corpses.Any(corpse => corpse.Id == enemy.Id))
                run.Corpses.Add(enemy);
        }
        Save();
        return false;
    }

    private bool InteractWithCorpses(RunData run, string justDefeatedId)
    {
        while (true)
        {
            var body = new List<string> { "The fallen are still here." };
            if (run.Corpses.Count == 0)
                body.Add("No bodies remain.");
            else
                body.AddRange(run.Corpses.Select(corpse => $"{corpse.Name}{(corpse.Resurrected ? " (already restored)" : "")}"));

            var options = run.Corpses.Select(corpse => $"Inspect {corpse.Name}").ToList();
            var restoreAvailable = run.Elixirs > 0 && run.Corpses.Any(corpse => !corpse.Resurrected);
            if (restoreAvailable)
                options.Add("Use item");
            options.Add("Move on");
            options.Add("Save & quit");
            var choice = options[SelectOption("THE FALLEN", body, options.ToArray())];

            if (choice == "Save & quit")
            {
                Save();
                return true;
            }
            if (choice == "Move on")
                return false;
            if (choice.StartsWith("Inspect ", StringComparison.Ordinal))
            {
                var corpseName = choice[8..];
                var corpse = run.Corpses.First(item => item.Name == corpseName);
                var details = new List<string> { corpse.Description };
                details.Add(corpse.Resurrected ? "The body has already been called back once." : "The body is still, but not wholly unfamiliar.");
                if (corpse.Id == justDefeatedId && !corpse.Resurrected && run.Elixirs > 0)
                    details.Add("Its fingers are curled around nothing.");
                ShowPanel(corpse.Name, details, "Back to the fallen");
                continue;
            }
            if (choice == "Use item")
            {
                var available = run.Corpses.Where(corpse => !corpse.Resurrected).ToList();
                var targetChoice = SelectOption("CHOOSE A CORPSE", ["The elixir is cold in your hand."], available.Select(corpse => corpse.Name).Append("Cancel").ToArray());
                if (targetChoice == available.Count)
                    continue;
                UseItemMenu(run, available[targetChoice]);
                if (run.CurrentEnemy is not null)
                {
                    Save();
                    return false;
                }
            }
        }
    }

    private bool UseItemMenu(RunData run, EnemyData? corpse = null)
    {
        if (run.Elixirs <= 0)
        {
            ShowPanel("ITEMS", ["You have no items."], "Back");
            return false;
        }
        if (corpse is { Resurrected: true })
            return false;

        var options = new[] { $"Life elixir (x{run.Elixirs})", "Cancel" };
        var selected = SelectOption("ITEMS", ["Choose an item."], options);
        if (selected == 1)
            return false;
        if (corpse is null && run.Player.Hp >= run.Player.MaxHp)
        {
            ShowPanel("Life elixir", ["You are already at full health."], "Back");
            return false;
        }

        run.Elixirs--;
        if (corpse is not null)
        {
            corpse.Hp = corpse.MaxHp;
            corpse.Attack += Math.Max(2, run.Cycle + 2);
            corpse.Description += " It remembers your first attack, and fury makes it strike harder.";
            corpse.Resurrected = true;
            corpse.WasResurrected = true;
            run.Corpses.RemoveAll(item => item.Id == corpse.Id);
            run.CurrentEnemy = corpse;
        }
        else
        {
            run.Player.Hp = run.Player.MaxHp;
        }

        Save();
        return true;
    }

    private static void InspectCorpses(RunData run)
    {
        if (run.Corpses.Count == 0)
        {
            ShowPanel("Corpses", ["No fallen enemies follow you."], "Back");
            return;
        }
        while (true)
        {
            var options = run.Corpses.Select(corpse => corpse.Name).Append("Back").ToArray();
            var selected = SelectOption("CORPSES", ["Some things remain on the road behind you."], options);
            if (selected == run.Corpses.Count)
                return;
            var corpse = run.Corpses[selected];
            ShowPanel(corpse.Name,
                [corpse.Description, corpse.Resurrected ? "It has already been restored once." : "The corpse is cold, but something about it seems unfinished."],
                "Back to corpses");
        }
    }

    private void HandleDeath(RunData run)
    {
        _save.Deaths++;
        _save.ActiveRun = null;
        var lines = new List<string> { "Your strength leaves you. The road takes another name." };
        if (_save.Deaths >= 2)
            lines.Add("A familiar thought returns: the fallen are not always finished.");
        if (_save.Deaths >= 4)
            lines.Add("You remember the merchant's words. Keep it close to what remains.");
        Save();
        var choice = SelectOption("You have fallen", lines, new[] { "Try again", "Return to main menu" });
        if (choice == 0)
            StartRun();
    }

    private void CompleteRun()
    {
        _save.RunsCompleted++;
        _save.ActiveRun = null;
        _save.GameCycle!.Completed = true;
        var unlocked = _save.Achievements.Add("Untouchable");
        Save();
        var lines = new List<string> { "The third seal breaks. For once, the road ends." };
        if (unlocked)
            lines.Add("Achievement unlocked: Untouchable");
        ShowPanel("Run complete", lines, "Return to the road");
    }

    private int PlayerDamage(RunData run, EnemyData enemy, bool ability)
    {
        var damage = run.Player.Attack + run.Player.Level + run.Weapon.DamageBonus;
        if (ability)
            damage += run.Weapon.AbilityDamage;

        var damageType = run.Weapon.DamageType;
        if (enemy.Mechanic == BossMechanic.IroncladBehemoth && enemy.Armor > 0 && damageType == DamageType.LightPhysical && ability)
            return 0;

        if (enemy.DamageWeakness == damageType)
            damage = (int)Math.Ceiling(damage * 1.5);
        else if (enemy.DamageResistance == damageType)
            damage = Math.Max(1, (int)Math.Ceiling(damage * 0.5));

        if (enemy.IsBoss)
        {
            switch (enemy.Mechanic)
            {
                case BossMechanic.DrownedInferno when damageType == DamageType.Water:
                case BossMechanic.Frostmaw when damageType == DamageType.Fire:
                    if (enemy.CoreExposed)
                        damage = (int)Math.Ceiling(damage * 1.5);
                    break;
                case BossMechanic.Frostmaw when damageType == DamageType.Water:
                    damage = Math.Max(1, (int)Math.Ceiling(damage * Math.Max(0.7, 1 - enemy.Armor * 0.1)));
                    break;
                case BossMechanic.PhantomDancer when damageType == DamageType.HeavyPhysical && ability && enemy.MechanicTurn % 3 != 2:
                    return 0;
                case BossMechanic.PhantomDancer when damageType == DamageType.HeavyPhysical && ability:
                    damage = (int)Math.Ceiling(damage * 1.5);
                    break;
                case BossMechanic.IroncladBehemoth when damageType == DamageType.LightPhysical && enemy.Armor > 0:
                    damage = Math.Max(1, (int)Math.Ceiling(damage * 0.7));
                    break;
                case BossMechanic.IroncladBehemoth when damageType == DamageType.LightPhysical:
                    damage = (int)Math.Ceiling(damage * 1.5);
                    break;
                case BossMechanic.BurrowingHorror when enemy.MechanicTurn == 2 && damageType == DamageType.Ranged:
                    return 0;
                case BossMechanic.BurrowingHorror when enemy.MechanicTurn == 0 && damageType == DamageType.Ranged && ability:
                    damage = (int)Math.Ceiling(damage * 1.5);
                    break;
                case BossMechanic.SkyTerror when enemy.MechanicTurn != 2 && (damageType is DamageType.HeavyMelee or DamageType.LightPhysical):
                    return 0;
                case BossMechanic.SkyTerror when enemy.MechanicTurn == 2 && (damageType is DamageType.HeavyMelee or DamageType.LightPhysical):
                    damage = (int)Math.Ceiling(damage * 1.5);
                    break;
            }
        }

        if (run.Weapon.Trait is WeaponTrait.Critical or WeaponTrait.Precision && Random.Shared.Next(100) < 25)
            damage *= 2;
        if (run.Weapon.Trait is WeaponTrait.ArmorPiercing or WeaponTrait.Precision && Random.Shared.Next(100) < 30 && enemy.DamageResistance == damageType)
            damage = Math.Max(damage, run.Player.Attack + run.Player.Level + run.Weapon.DamageBonus);
        return Math.Max(0, damage);
    }

    private static string ApplyWeaponEffects(WeaponData weapon, EnemyData enemy, bool ability)
    {
        switch (weapon.Trait)
        {
            case WeaponTrait.Burning when enemy.Immunity != StatusImmunity.Burning && Random.Shared.Next(100) < 25:
                enemy.BurnTurns = 2;
                return "It begins to burn.";
            case WeaponTrait.Slowing when enemy.Immunity != StatusImmunity.Slowing && Random.Shared.Next(100) < 30:
                enemy.SlowTurns = 2;
                return "Its movements slow.";
            case WeaponTrait.Bleeding when enemy.Immunity != StatusImmunity.Bleeding && Random.Shared.Next(100) < 25:
                enemy.BleedTurns = 2;
                return "It begins to bleed.";
            case WeaponTrait.Staggering when enemy.Immunity != StatusImmunity.Staggering && Random.Shared.Next(100) < 25:
                enemy.Staggered = true;
                return "The blow staggers it.";
        }

        if (enemy.Mechanic == BossMechanic.IroncladBehemoth && enemy.Armor > 0)
        {
            if (weapon.DamageType is DamageType.HeavyPhysical or DamageType.HeavyMelee)
            {
                enemy.Armor--;
                return enemy.Armor == 0 ? "Its armor breaks apart, exposing vulnerable spots!" : $"The heavy blow cracks its armor ({enemy.Armor} layers remain).";
            }
            if (weapon.DamageType == DamageType.LightPhysical && !ability)
            {
                enemy.Armor--;
                return enemy.Armor == 0 ? "Your normal strike wears away the last armor layer! Its vulnerable spots are exposed." : $"Your normal strike wears away an armor layer ({enemy.Armor} remain).";
            }
        }
        if (enemy.Mechanic == BossMechanic.Frostmaw && weapon.DamageType == DamageType.Water)
        {
            enemy.Armor = Math.Min(3, enemy.Armor + 1);
            return "The water freezes across its shell, strengthening its armor.";
        }
        if (enemy.Mechanic == BossMechanic.DrownedInferno && weapon.DamageType == DamageType.Water)
        {
            enemy.CoreExposed = true;
            return "The water cools its armor, exposing the core.";
        }
        if (enemy.Mechanic == BossMechanic.Frostmaw && weapon.DamageType == DamageType.Fire)
        {
            enemy.CoreExposed = true;
            return "The ice melts, exposing its core.";
        }
        return "";
    }

    private static bool TickEnemyStatuses(EnemyData enemy)
    {
        var damage = 0;
        if (enemy.BurnTurns > 0)
        {
            damage += 2;
            enemy.BurnTurns--;
        }
        if (enemy.BleedTurns > 0)
        {
            damage += 2;
            enemy.BleedTurns--;
        }
        enemy.Hp = Math.Max(0, enemy.Hp - damage);
        return enemy.Hp <= 0;
    }

    private static string BossStateLine(EnemyData enemy) => enemy.Mechanic switch
    {
        BossMechanic.DrownedInferno when enemy.CoreExposed => "Its cooled armor leaves the core exposed.",
        BossMechanic.DrownedInferno => "Its living flame surges behind a hardened shell.",
        BossMechanic.Frostmaw when enemy.CoreExposed => "Melted ice leaves its core exposed.",
        BossMechanic.Frostmaw when enemy.Armor > 0 => $"Frozen armor has strengthened ({enemy.Armor} layers); water will reinforce it further.",
        BossMechanic.Frostmaw => "Frozen armor encases its body.",
        BossMechanic.PhantomDancer when enemy.MechanicTurn % 3 == 2 => "It has just finished a combo and is briefly vulnerable.",
        BossMechanic.PhantomDancer => "It flickers between movements, preparing a swift combo.",
        BossMechanic.IroncladBehemoth => enemy.Armor > 0
            ? $"Its armor has {enemy.Armor} layers remaining. Normal attacks wear it down; Flurry cannot damage it yet."
            : "Its armor is broken. Flurry can now strike its vulnerable spots.",
        BossMechanic.BurrowingHorror when enemy.MechanicTurn == 2 => "It is fully beneath the ground; ranged attacks cannot reach it.",
        BossMechanic.BurrowingHorror when enemy.MechanicTurn == 1 => "It is partly submerged, but a precise ranged shot can still reach it.",
        BossMechanic.BurrowingHorror => "It has surfaced; a precise shot can exploit the brief opening.",
        BossMechanic.SkyTerror when enemy.MechanicTurn == 2 => "It has landed briefly, within reach of a heavy melee strike.",
        BossMechanic.SkyTerror => "It circles above, beyond the reach of melee attacks.",
        _ => ""
    };

    private static void AdvanceBossMechanic(EnemyData enemy)
    {
        if (!enemy.IsBoss)
            return;
        enemy.MechanicTurn = enemy.Mechanic switch
        {
            BossMechanic.PhantomDancer => (enemy.MechanicTurn + 1) % 3,
            BossMechanic.BurrowingHorror => (enemy.MechanicTurn + 1) % 3,
            BossMechanic.SkyTerror => (enemy.MechanicTurn + 1) % 3,
            _ => enemy.MechanicTurn
        };
    }

    private static int XpForNextLevel(int level) => BaseXpToLevel + (level - 1) * 25;

    private static string WeaponDetails(WeaponData weapon) =>
        $"{weapon.Name} ({weapon.DamageType}) — {weapon.Description} Ability: {weapon.AbilityName}. {weapon.AbilityDescription}";

    private static string[] InventoryLines(RunData run) =>
    [
        WeaponDetails(run.Weapon),
        $"Coins: {run.Coins}",
        run.Elixirs > 0
            ? $"Life elixir x{run.Elixirs}: Even a lost soul can be restored to its former glory."
            : "Life elixir: none."
    ];

    private void ShowAchievements()
    {
        var achievements = new[]
        {
            ("First Blood", "Defeat your first monster."),
            ("Second Chances", "Restore and defeat a fallen foe."),
            ("Untouchable", "Complete a run without dying.")
        };
        var lines = achievements.Select(achievement =>
            $"{(_save.Achievements.Contains(achievement.Item1) ? "[UNLOCKED]" : "[LOCKED]   ")} {achievement.Item1}: {achievement.Item2}");
        ShowPanel("Achievements", lines, "Back");
    }

    private void ShowHistory()
    {
        ShowPanel("History",
        [
            $"Deaths: {_save.Deaths} | Runs started: {_save.RunsStarted} | Runs completed: {_save.RunsCompleted}",
            $"Previous weapons: {(_save.PreviousWeaponChoices.Count == 0 ? "none" : string.Join(", ", _save.PreviousWeaponChoices.TakeLast(6)))}",
            $"Bosses faced: {(_save.PreviousBosses.Count == 0 ? "none" : string.Join(", ", _save.PreviousBosses.TakeLast(6)))}"
        ], "Back");
    }

    private bool Unlock(string achievement) => _save.Achievements.Add(achievement);

    private SaveData LoadSave()
    {
        var legacySavePath = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(_savePath)!)!, "NothingEverEnds", "save.json");
        var path = File.Exists(_savePath) ? _savePath : legacySavePath;
        if (!File.Exists(path))
            return new SaveData();
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<SaveData>(json, JsonOptions)
            ?? throw new InvalidDataException($"The save file '{_savePath}' contains no game data.");
    }

    private void Save()
    {
        var directory = Path.GetDirectoryName(_savePath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = _savePath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(_save, JsonOptions));
        File.Move(temporaryPath, _savePath, true);
    }

    private static int SelectOption(string title, IEnumerable<string> body, params string[] options) =>
        SelectOption(title, body, options, null, null);

    private static int SelectOption(string title, IEnumerable<string> body, string hudLeft, string hudRight, params string[] options) =>
        SelectOption(title, body, options, hudLeft, hudRight);

    private static int SelectOption(string title, IEnumerable<string> body, string[] options, string? hudLeft, string? hudRight)
    {
        if (options.Length == 0)
            throw new ArgumentException("A menu must contain at least one option.", nameof(options));
        var lines = body.SelectMany(WrapText).ToArray();
        var selected = 0;
        while (true)
        {
            DrawScreen(title, lines, options, selected, hudLeft, hudRight);
            if (Console.IsInputRedirected)
            {
                var input = Console.ReadLine();
                if (input is null)
                    return options.Length - 1;
                if (int.TryParse(input, out var number) && number >= 1 && number <= options.Length)
                    return number - 1;
                if (input.Length == 0)
                    return selected;
                continue;
            }

            var key = Console.ReadKey(true).Key;
            switch (key)
            {
                case ConsoleKey.UpArrow:
                    selected = Math.Max(0, selected - 2);
                    break;
                case ConsoleKey.DownArrow:
                    selected = Math.Min(options.Length - 1, selected + 2);
                    break;
                case ConsoleKey.LeftArrow:
                    if (selected % 2 == 1)
                        selected--;
                    break;
                case ConsoleKey.RightArrow:
                    if (selected % 2 == 0 && selected + 1 < options.Length)
                        selected++;
                    break;
                case ConsoleKey.Enter:
                    return selected;
            }
        }
    }

    private static void ShowPanel(string title, IEnumerable<string> body, string button)
    {
        SelectOption(title, body, button);
    }

    private static IEnumerable<string> WrapText(string text)
    {
        const int maxWidth = 90;
        if (string.IsNullOrEmpty(text))
        {
            yield return "";
            yield break;
        }
        while (text.Length > maxWidth)
        {
            var split = text.LastIndexOf(' ', maxWidth);
            if (split <= 0)
                split = maxWidth;
            yield return text[..split];
            text = text[split..].TrimStart();
        }
        yield return text;
    }

    private static void DrawScreen(string title, IReadOnlyList<string> body, IReadOnlyList<string> options, int selected, string? hudLeft, string? hudRight)
    {
        if (!Console.IsOutputRedirected)
            Console.Clear();
        var width = Math.Clamp(Console.IsOutputRedirected ? 100 : Console.WindowWidth - 1, 50, 100);
        var inner = width - 2;
        var half = (inner - 3) / 2;
        if (hudLeft is not null || hudRight is not null)
        {
            var left = hudLeft ?? "";
            var right = hudRight ?? "";
            if (!Console.IsOutputRedirected)
                Console.SetCursorPosition(Math.Min(left.Length + 1, width - 1), 0);
            Console.Write(left);
            if (!Console.IsOutputRedirected && right.Length > 0)
                Console.SetCursorPosition(Math.Max(left.Length + 1, width - right.Length), 0);
            if (right.Length > 0)
                Console.WriteLine(right);
            else
                Console.WriteLine();
        }
        Console.WriteLine("+" + new string('-', inner) + "+");
        WriteBoxLine(title.ToUpperInvariant(), inner);
        Console.WriteLine("+" + new string('-', inner) + "+");
        foreach (var line in body)
            WriteBoxLine(line, inner);
        Console.WriteLine("+" + new string('-', inner) + "+");
        for (var row = 0; row < (options.Count + 1) / 2; row++)
        {
            var firstIndex = row * 2;
            var secondIndex = firstIndex + 1;
            Console.Write("|");
            WriteButton(options[firstIndex], firstIndex == selected, half);
            Console.Write(" ");
            if (secondIndex < options.Count)
                WriteButton(options[secondIndex], secondIndex == selected, half);
            else
                Console.Write(new string(' ', half));
            Console.Write(new string(' ', inner - (half * 2 + 1)));
            Console.WriteLine("|");
        }
        WriteBoxLine("Use arrow keys to select, then press Enter.", inner);
        Console.WriteLine("+" + new string('-', inner) + "+");
    }

    private static void WriteBoxLine(string text, int width)
    {
        if (text.Length > width)
            text = text[..width];
        Console.WriteLine("|" + text.PadRight(width) + "|");
    }

    private static void WriteButton(string label, bool isSelected, int width)
    {
        var maxLabelLength = Math.Max(0, width - 4);
        var visibleLabel = label.Length > maxLabelLength
            ? label[..Math.Max(0, maxLabelLength - 3)] + "..."
            : label;
        var button = "[ " + visibleLabel.PadRight(maxLabelLength) + " ]";
        if (isSelected)
            Console.ForegroundColor = ConsoleColor.Yellow;
        Console.Write(button.PadRight(width));
        if (isSelected)
            Console.ResetColor();
    }

    private static EnemyData MakeMonster(int cycle, int encounterIndex)
    {
        var templates = new[]
        {
            ("Mossling", "A small creature with a coat of damp leaves.", 25, 5, 10),
            ("Hollow Hound", "It sniffs at the air where your shadow falls.", 31, 7, 10),
            ("Grave Moth", "Dust clings to its wings like old names.", 36, 8, 10),
            ("Ashbound", "A figure that seems to remember being warm.", 40, 9, 10)
        };
        var template = templates[(cycle * 2 + encounterIndex) % templates.Length];
        var xpRewards = new[] { (15, 23), (14, 18), (20, 28) };
        var xpReward = cycle >= 0 && cycle < xpRewards.Length
            ? encounterIndex == 0 ? xpRewards[cycle].Item1 : xpRewards[cycle].Item2
            : throw new ArgumentOutOfRangeException(nameof(cycle), "There are only three floors.");
        var scale = cycle * 8;
        return new EnemyData
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = template.Item1,
            Description = template.Item2,
            MaxHp = template.Item3 + scale,
            Hp = template.Item3 + scale,
            Attack = template.Item4 + cycle * 2,
            XpReward = xpReward,
            CoinReward = template.Item5 + cycle,
            Weakness = Element.None,
            Resistance = Element.None,
            DamageWeakness = DamageType.None,
            DamageResistance = DamageType.None
        };
    }

    private void LockBossForFloor(WeaponData selected, int floor)
    {
        var cycleData = _save.GameCycle!;
        if (cycleData.BossSequence.Count > floor)
            return;
        if (cycleData.BossSequence.Count != floor)
            throw new InvalidOperationException("Bosses must be locked in floor order.");

        if (floor == 0)
            cycleData.FirstWeaponName = selected.Name;
        cycleData.BossSequence.Add(MakeBoss(selected.CounterBoss, floor));
        Save();
    }

    private static EnemyData MakeBoss(BossKind kind, int cycle)
    {
        var template = kind switch
        {
            BossKind.DrownedInferno => ("Drowned Inferno", "A powerful creature of living fire. Water cools its armor and exposes a vulnerable core.", 66, 13, DamageType.Water, DamageType.Fire, StatusImmunity.Burning, BossMechanic.DrownedInferno, 0),
            BossKind.Frostmaw => ("Frostmaw", "A giant creature encased in ice and frozen armor. Fire melts its shell and exposes its core.", 72, 15, DamageType.Fire, DamageType.Water, StatusImmunity.Slowing, BossMechanic.Frostmaw, 0),
            BossKind.PhantomDancer => ("Phantom Dancer", "A swift spectral warrior. It evades heavy blows, but leaves an opening after each combo.", 82, 10, DamageType.LightPhysical, DamageType.HeavyPhysical, StatusImmunity.Staggering, BossMechanic.PhantomDancer, 0),
            BossKind.IroncladBehemoth => ("Ironclad Behemoth", "A gigantic creature protected by layered metal armor. Normal strikes wear down its armor; a flurry will only hurt it once the armor is gone.", 64, 14, DamageType.HeavyPhysical, DamageType.LightPhysical, StatusImmunity.Bleeding, BossMechanic.IroncladBehemoth, 3),
            BossKind.BurrowingHorror => ("Burrowing Horror", "A giant underground predator that surfaces only briefly before vanishing beneath the ground.", 72, 12, DamageType.HeavyMelee, DamageType.Ranged, StatusImmunity.None, BossMechanic.BurrowingHorror, 0),
            BossKind.SkyTerror => ("Sky Terror", "A massive flying creature. It lands briefly between its attacks, opening itself to melee strikes.", 92, 28, DamageType.Ranged, DamageType.HeavyMelee, StatusImmunity.None, BossMechanic.SkyTerror, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown boss type.")
        };
        var hp = template.Item3 + cycle * 8;
        return new EnemyData
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = template.Item1,
            Description = template.Item2,
            MaxHp = hp,
            Hp = hp,
            Attack = template.Item4 + cycle,
            XpReward = 35,
            CoinReward = 25,
            IsBoss = true,
            DamageWeakness = template.Item5,
            DamageResistance = template.Item6,
            Immunity = template.Item7,
            Mechanic = template.Item8,
            Armor = template.Item9
        };
    }

    private static WeaponData[] GetWeaponOffers(int cycle) => cycle switch
    {
        0 => [Weapons.Emberfang(), Weapons.Tidecaller()],
        1 => [Weapons.Skullcrusher(), Weapons.Whisperfang()],
        2 => [Weapons.Deadeye(), Weapons.Executioner()],
        _ => throw new ArgumentOutOfRangeException(nameof(cycle), "There are only three weapon pairs.")
    };

    private static EnemyData CloneEnemy(EnemyData enemy) => new()
    {
        Id = enemy.Id,
        Name = enemy.Name,
        Description = enemy.Description,
        MaxHp = enemy.MaxHp,
        Hp = enemy.MaxHp,
        Attack = enemy.Attack,
        XpReward = enemy.XpReward,
        CoinReward = enemy.CoinReward,
        IsBoss = true,
        Weakness = enemy.Weakness,
        Resistance = enemy.Resistance,
        DamageWeakness = enemy.DamageWeakness,
        DamageResistance = enemy.DamageResistance,
        Immunity = enemy.Immunity,
        Mechanic = enemy.Mechanic,
        MechanicTurn = enemy.MechanicTurn,
        Armor = enemy.Armor,
        CoreExposed = enemy.CoreExposed,
        Staggered = enemy.Staggered,
        BurnTurns = enemy.BurnTurns,
        SlowTurns = enemy.SlowTurns,
        BleedTurns = enemy.BleedTurns
    };

    private sealed class SaveData
    {
        public int Deaths { get; set; }
        public int RunsStarted { get; set; }
        public int RunsCompleted { get; set; }
        public int GameCyclesStarted { get; set; }
        public bool MechanicsDiscovered { get; set; }
        public GameCycleData? GameCycle { get; set; }
        public HashSet<string> Achievements { get; set; } = [];
        public List<string> PreviousWeaponChoices { get; set; } = [];
        public List<string> PreviousBosses { get; set; } = [];
        public RunData? ActiveRun { get; set; }
    }

    private sealed class GameCycleData
    {
        public int Number { get; set; }
        public string FirstWeaponName { get; set; } = "";
        public bool Completed { get; set; }
        public List<EnemyData> BossSequence { get; set; } = [];
    }

    private sealed class RunData
    {
        public PlayerData Player { get; set; } = new();
        public WeaponData Weapon { get; set; } = Weapons.Unarmed();
        public int Coins { get; set; }
        public int Elixirs { get; set; }
        public int EncounterIndex { get; set; }
        public int Cycle { get; set; }
        public bool MerchantWeaponChosen { get; set; }
        public bool MerchantElixirBought { get; set; }
        public bool MerchantVisited { get; set; }
        public MapData? Map { get; set; }
        public EnemyData? CurrentEnemy { get; set; }
        public EnemyData? PendingBoss { get; set; }
        public List<EnemyData> Corpses { get; set; } = [];
    }

    private sealed class MapData
    {
        public int PlayerX { get; set; }
        public int PlayerY { get; set; }
        public int MerchantX { get; set; } = -1;
        public int MerchantY { get; set; } = -1;
        public int ExitX { get; set; } = -1;
        public int ExitY { get; set; } = -1;
        public int MonstersDefeated { get; set; }
        public bool ExitReached { get; set; }
        public List<EnemyData> Monsters { get; set; } = [];
        public List<MerchantData> Merchants { get; set; } = [];
    }

    private sealed class MerchantData
    {
        public int X { get; set; }
        public int Y { get; set; }
        public bool ElixirOnly { get; set; }
        public bool ElixirPurchased { get; set; }
        public bool Visited { get; set; }
    }

    private sealed class PlayerData
    {
        public int Hp { get; set; } = 58;
        public int MaxHp { get; set; } = 58;
        public int Attack { get; set; } = 8;
        public int Level { get; set; } = 1;
        public int Xp { get; set; }
    }

    private sealed class WeaponData
    {
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public Element Element { get; set; }
        public DamageType DamageType { get; set; }
        public WeaponTrait Trait { get; set; }
        public BossKind CounterBoss { get; set; }
        public int DamageBonus { get; set; }
        public int AbilityDamage { get; set; }
        public string AbilityName { get; set; } = "";
        public string AbilityDescription { get; set; } = "";
    }

    private sealed class EnemyData
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public int MaxHp { get; set; }
        public int Hp { get; set; }
        public int Attack { get; set; }
        public int XpReward { get; set; }
        public int CoinReward { get; set; }
        public bool IsBoss { get; set; }
        public Element Weakness { get; set; }
        public Element Resistance { get; set; }
        public DamageType DamageWeakness { get; set; }
        public DamageType DamageResistance { get; set; }
        public StatusImmunity Immunity { get; set; }
        public BossMechanic Mechanic { get; set; }
        public int MechanicTurn { get; set; }
        public int Armor { get; set; }
        public bool CoreExposed { get; set; }
        public bool Staggered { get; set; }
        public int BurnTurns { get; set; }
        public int SlowTurns { get; set; }
        public int BleedTurns { get; set; }
        public bool Resurrected { get; set; }
        public bool WasResurrected { get; set; }
        public int MapX { get; set; }
        public int MapY { get; set; }
    }

    private enum Element
    {
        None,
        Fire,
        Wind,
        Water,
        Earth
    }

    private enum DamageType
    {
        None,
        Fire,
        Water,
        HeavyPhysical,
        LightPhysical,
        Ranged,
        HeavyMelee
    }

    private enum WeaponTrait
    {
        None,
        Burning,
        Slowing,
        Staggering,
        Critical,
        ArmorPiercing,
        Precision,
        Bleeding
    }

    private enum BossKind
    {
        None,
        DrownedInferno,
        Frostmaw,
        PhantomDancer,
        IroncladBehemoth,
        BurrowingHorror,
        SkyTerror
    }

    private enum BossMechanic
    {
        None,
        DrownedInferno,
        Frostmaw,
        PhantomDancer,
        IroncladBehemoth,
        BurrowingHorror,
        SkyTerror
    }

    private enum StatusImmunity
    {
        None,
        Burning,
        Slowing,
        Staggering,
        Bleeding
    }

    private static class Weapons
    {
        public static WeaponData Unarmed() => new()
        {
            Name = "Worn blade",
            Description = "A plain blade with a familiar balance.",
            DamageType = DamageType.LightPhysical,
            DamageBonus = 0,
            AbilityDamage = 5,
            AbilityName = "Measured cut",
            AbilityDescription = "A deliberate strike that deals extra damage."
        };

        public static WeaponData Emberfang() => new()
        {
            Name = "Emberfang",
            Description = "A fast fire sword whose direct strikes may leave a burning wound.",
            Element = Element.Fire,
            DamageType = DamageType.Fire,
            Trait = WeaponTrait.Burning,
            CounterBoss = BossKind.DrownedInferno,
            DamageBonus = 4,
            AbilityDamage = 6,
            AbilityName = "Kindling arc",
            AbilityDescription = "A swift, fire-edged cut with a chance to ignite."
        };

        public static WeaponData Tidecaller() => new()
        {
            Name = "Tidecaller",
            Description = "A water wand whose surging blows can slow its target.",
            Element = Element.Water,
            DamageType = DamageType.Water,
            Trait = WeaponTrait.Slowing,
            CounterBoss = BossKind.Frostmaw,
            DamageBonus = 3,
            AbilityDamage = 8,
            AbilityName = "Undertow",
            AbilityDescription = "A rushing wave that may hinder the enemy's movements."
        };

        public static WeaponData Skullcrusher() => new()
        {
            Name = "Skullcrusher",
            Description = "A heavy mace that breaks armor and can stagger its target.",
            DamageType = DamageType.HeavyPhysical,
            Trait = WeaponTrait.Staggering,
            CounterBoss = BossKind.PhantomDancer,
            DamageBonus = 6,
            AbilityDamage = 8,
            AbilityName = "Faultline",
            AbilityDescription = "A slow, crushing strike capable of cracking armor."
        };

        public static WeaponData Whisperfang() => new()
        {
            Name = "Whisperfang",
            Description = "Twin daggers deliver quick strikes with a high critical chance, but struggle against armor.",
            DamageType = DamageType.LightPhysical,
            Trait = WeaponTrait.Critical,
            CounterBoss = BossKind.IroncladBehemoth,
            DamageBonus = 2,
            AbilityDamage = 5,
            AbilityName = "Flurry",
            AbilityDescription = "A quick succession of cuts with a chance to strike critically."
        };

        public static WeaponData Deadeye() => new()
        {
            Name = "Deadeye",
            Description = "A precise longbow with a chance to pierce armor or land a critical hit.",
            DamageType = DamageType.Ranged,
            Trait = WeaponTrait.Precision,
            CounterBoss = BossKind.BurrowingHorror,
            DamageBonus = 4,
            AbilityDamage = 8,
            AbilityName = "Piercing shot",
            AbilityDescription = "A carefully aimed arrow that can punch through defenses."
        };

        public static WeaponData Executioner() => new()
        {
            Name = "Executioner",
            Description = "A slow, powerful two-handed battle axe that can inflict bleeding.",
            DamageType = DamageType.HeavyMelee,
            Trait = WeaponTrait.Bleeding,
            CounterBoss = BossKind.SkyTerror,
            DamageBonus = 7,
            AbilityDamage = 10,
            AbilityName = "Headsman's fall",
            AbilityDescription = "A heavy overhead blow that may leave a bleeding wound."
        };
    }
}
