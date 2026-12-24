-- A button under the friends button during a battle; it opens a small window that calls helpers (.trio).
-- Started by the server when a PvE battle begins, or by ".trio button"; ends with the battle. The server side is MinigameService.RunTrioButton.
Include("API/Globals.lua");
Include("API/Utilities.lua");
Include("API/ControlClasses.lua");

BUTTON_NAME = "TrioCallButton";
PANEL_NAME = "TrioCallPanel";
WIDTH, HEIGHT, MARGIN, ROW = 340, 398, 20, 35;
HEADING = 30;

PLAIN = { "GUI/Buttons/Button_Red01.dds", 4 };    -- picture, and how many looks it holds from top to bottom
CHOSEN = { "GUI/Buttons/Button_Green05.dds", 4 };
BAR = { "GUI/Buttons/Button_Blue01.dds", 1 };
CALL = { "GUI/Button_Blank_Orange.bmp", 1 };         -- as PASS, DRAW and FLEE

SCHOOLS = { "Fire", "Ice", "Storm", "Myth", "Life", "Death", "Balance" };

picked = {};       -- schools in the order they were clicked, none = the server chooses
level = "";        -- "" = the player's own level
control = "auto";
called = false;
choices = {};      -- buttons that show whether they are chosen
actions = {};      -- button name -> what a click does

-- The server runs these words as ".trio <words>".
function Send(words)
   SendProcessMessage("MSG_SKULLRIDERS_REWARDS", { gameName = words, score = 1 });
end

-- No pcall anywhere: the game pauses a script at any moment, and Lua 5.1 cannot pause inside one ("attempt to yield").
function Paint(button, look)
   button.SetButtonMaterial(CreateTileMaterialClass(look[1], 1, look[2]));
end

function RemoveOld(name)
   -- A script the server stopped may leave its windows behind.
   local old = OpenClass(FindNamedWindow(name));
   if (old) then
      old.DetachSelf();
   end
end

function FriendsRect()
   local friends = OpenClass(FindNamedWindow("btnFriends"));
   if (not friends) then
      Log("TrioButton: btnFriends not found");
      return { 10, 136, 74, 200 };
   end
   return GetRectFromString(friends.ScreenWindow());
end

-- The letters of FLEE: without a style of its own a button writes in dim grey.
function BorrowLetters()
   local planning = OpenClass(FindNamedWindow("PlanningPhase"));
   local flee = planning and planning.FindNamedWindow("Flee");
   if (not flee) then
      Log("TrioButton: FLEE not found, the letters stay grey");
      return nil;
   end
   return flee.GetWindowStyle();
end

function AddSprite(panel, texture, x, y, width, height)
   local sprite = CreateSpriteClass(texture, MakeRectString(x, y, x + width, y + height), true, panel);
   sprite.m_Style = "HAS_NO_BORDER|DO_NOT_CAPTURE_MOUSE";
end

function AddButton(panel, label, x, y, width, look, action, isChosen)
   local name = "TrioCall_" .. label;
   local button = CreateButtonClass(name, label, MakeRectString(x, y, x + width, y + 31), true, panel);
   button.SetName(name);
   button.SetStyle("HAS_NO_BORDER");
   button.SetColor("FFFFFFFF"); -- a button made by a script starts at half brightness
   if (letters) then
      button.SetWindowStyle(letters);
   end
   Paint(button, look);
   actions[name] = action;
   if (isChosen) then
      table.insert(choices, { button = button, isChosen = isChosen, shown = false });
   end
end

-- A title over a group: the same button without an action, so it gets the same readable font.
function AddHeading(panel, text, y)
   AddButton(panel, text, MARGIN, y, WIDTH - 2 * MARGIN, BAR);
end

function ShowChoices()
   for _, choice in ipairs(choices) do
      local on = choice.isChosen();
      if (on ~= choice.shown) then
         choice.shown = on;
         Paint(choice.button, on and CHOSEN or PLAIN);
      end
   end
end

function PickedAt(school)
   for i, name in ipairs(picked) do
      if (name == school) then
         return i;
      end
   end
end

function ToggleSchool(school)
   local at = PickedAt(school);
   if (at) then
      table.remove(picked, at);
      return;
   end
   table.insert(picked, school);
   if (#picked > 3) then
      table.remove(picked, 1);
   end
end

function CallHelpers()
   Send(string.lower(table.concat(picked, " ") .. " " .. level));
   if (control == "manual") then
      Send("manual");
   end
   called = true;
end

function SetControl(mode)
   control = mode;
   if (called) then
      Send(mode);
   end
end

function CreatePanel(under)
   local left = math.min((under[1] + under[3] - WIDTH) / 2, GetScreenWidth() - WIDTH);
   local top = under[4] + 54;
   local panel = CreateWindowClass(MakeRectString(left, top, left + WIDTH, top + HEIGHT), false, "class Window", nil);
   panel.SetName(PANEL_NAME);
   panel.m_Style = "HAS_NO_BORDER";

   AddSprite(panel, "GUI/Backgrounds/Background_Message_Box05.dds", 0, 0, WIDTH, HEIGHT);
   local art, right, bottom = "GUI/Art/Art_Message_Box_", WIDTH - 32, HEIGHT - 32;
   AddSprite(panel, art .. "T.dds", 32, 0, WIDTH - 64, 32);
   AddSprite(panel, art .. "B.dds", 32, bottom, WIDTH - 64, 32);
   AddSprite(panel, art .. "L.dds", 0, 32, 32, HEIGHT - 64);
   AddSprite(panel, art .. "R.dds", right, 32, 32, HEIGHT - 64);
   AddSprite(panel, art .. "TL.dds", 0, 0, 32, 32);
   AddSprite(panel, art .. "TR.dds", right, 0, 32, 32);
   AddSprite(panel, art .. "BL.dds", 0, bottom, 32, 32);
   AddSprite(panel, art .. "BR.dds", right, bottom, 32, 32);

   local half = (WIDTH - 2 * MARGIN + 4) / 2;
   local y = MARGIN;
   AddHeading(panel, "School (up to 3)", y);
   y = y + HEADING + 4;
   for i, school in ipairs(SCHOOLS) do
      local x = MARGIN + ((i - 1) % 2) * half;
      local top = y + math.floor((i - 1) / 2) * ROW;
      AddSprite(panel, "GUI/Icons/Icon_SM_" .. school .. ".dds", x, top + 1, 30, 30);
      AddButton(panel, school, x + 34, top, half - 38, PLAIN, function() ToggleSchool(school); end,
         function() return PickedAt(school) ~= nil; end);
   end
   AddButton(panel, "Any", MARGIN + half + 34, y + 3 * ROW, half - 38, PLAIN, function() picked = {}; end,
      function() return #picked == 0; end);

   y = y + 4 * ROW + 2;
   AddHeading(panel, "Level", y);
   y = y + HEADING + 4;
   for i, text in ipairs({ "Mine", "60", "100", "190" }) do
      local value = text == "Mine" and "" or text;
      AddButton(panel, text, MARGIN + (i - 1) * half / 2, y, half / 2 - 4, PLAIN, function() level = value; end,
         function() return level == value; end);
   end

   y = y + ROW + 2;
   AddHeading(panel, "Who picks their cards", y);
   y = y + HEADING + 4;
   AddButton(panel, "Computer", MARGIN, y, half - 4, PLAIN, function() SetControl("auto"); end,
      function() return control == "auto"; end);
   AddButton(panel, "Me", MARGIN + half, y, half - 4, PLAIN, function() SetControl("manual"); end,
      function() return control == "manual"; end);

   y = y + ROW + 6;
   AddButton(panel, "Call", MARGIN, y, half - 4, CALL, CallHelpers);
   AddButton(panel, "Dismiss", MARGIN + half, y, half - 4, PLAIN, function() called = false; Send("leave"); end);
   return panel;
end

function main()
   Log("TrioButton: started");
   RemoveOld(BUTTON_NAME);
   RemoveOld(PANEL_NAME);
   RegisterEvent("WB_BUTTONUP");
   RegisterEvent("OnLeaveCombat");

   local friends = FriendsRect();
   local x = (friends[1] + friends[3]) / 2 - 24; -- this picture fills its square, the friends one has an edge around it
   local button = CreateButtonClass(BUTTON_NAME, "", MakeRectString(x, friends[4], x + 48, friends[4] + 48), true);
   button.SetName(BUTTON_NAME);
   button.SetStyle("HAS_NO_BORDER|EFFECT_SCALE");
   button.SetColor("FFFFFFFF");
   Paint(button, { "GUI/Buttons/Button_Group.dds", 1 });

   letters = BorrowLetters();
   local panel = CreatePanel(friends);
   local open = false;
   actions[BUTTON_NAME] = function()
      open = not open;
      panel.SetVisible(open);
   end;
   ShowChoices();
   SendProcessMessage("MSG_SKULLRIDERS_REWARDS", { gameName = "", score = 0 }); -- the button is up

   while (true) do
      local event = GetEvent();
      if (event.EventName == "OnLeaveCombat") then
         break;
      elseif (event.EventName == "WB_BUTTONUP" and actions[event.Name]) then
         actions[event.Name]();
         ShowChoices();
      end
   end

   UnregisterEvent("WB_BUTTONUP");
   UnregisterEvent("OnLeaveCombat");
   panel.DetachSelf();
   button.DetachSelf();
   Log("TrioButton: ended");
end
