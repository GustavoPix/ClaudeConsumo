-- Gera os sprites do Clawd no Aseprite: trabalhando, parado, aguardando e dormindo.
-- Uso: aseprite -b --script-param art=<pasta art> --script-param assets=<pasta Assets> --script clawd.lua
--
-- Cada animação gera <nome>.aseprite (fonte), <nome>.png (sprite sheet horizontal)
-- e <nome>.json (duração de cada quadro, lida pelo app).

local W, H = 24, 20
local outDir = app.params["art"]
local assetsDir = app.params["assets"]

local function rgba(r, g, b, a) return app.pixelColor.rgba(r, g, b, a or 255) end
local ORANGE  = rgba(217, 119, 87)
local ORANGE2 = rgba(190, 98, 70)    -- sombra
local EYE     = rgba(35, 24, 20)
local MOUTH   = rgba(90, 40, 32)
local LID     = rgba(150, 156, 166)
local LID_HI  = rgba(196, 201, 209)
local BASE    = rgba(78, 82, 90)
local GLOW    = rgba(255, 214, 160)
local GLOW2   = rgba(255, 170, 110)
local ZCOL    = rgba(200, 215, 255)
local BANG    = rgba(255, 196, 64)   -- "!"
local QUEST   = rgba(140, 200, 255)  -- "?"

local function rect(img, x, y, w, h, c)
  for yy = y, y + h - 1 do
    for xx = x, x + w - 1 do
      if xx >= 0 and yy >= 0 and xx < W and yy < H then img:drawPixel(xx, yy, c) end
    end
  end
end

local function zGlyph(img, x, y)
  rect(img, x, y, 4, 1, ZCOL)
  rect(img, x + 2, y + 1, 1, 1, ZCOL)
  rect(img, x + 1, y + 2, 1, 1, ZCOL)
  rect(img, x, y + 3, 4, 1, ZCOL)
end

-- durations: lista com a duração (ms) de cada quadro
local function newSheet(durations, drawFn, name)
  local frames = #durations
  local spr = Sprite(W, H, ColorMode.RGB)
  for i = 2, frames do spr:newEmptyFrame() end
  local layer = spr.layers[1]
  for i = 1, frames do
    local cel = spr:newCel(layer, i)
    drawFn(cel.image, i)
    spr.frames[i].duration = durations[i] / 1000
  end
  spr:saveAs(app.fs.joinPath(outDir, name .. ".aseprite"))
  app.command.ExportSpriteSheet {
    ui = false, askOverwrite = false,
    type = SpriteSheetType.HORIZONTAL,
    textureFilename = app.fs.joinPath(assetsDir, name .. ".png"),
    dataFilename = app.fs.joinPath(assetsDir, name .. ".json"),
    dataFormat = SpriteSheetDataFormat.JSON_ARRAY,
  }
  spr:close()
end

-- Clawd em pé (base para "parado" e "aguardando").
-- x0 = coluna esquerda do corpo; stretch = quanto o corpo se estica para cima.
local function standing(img, x0, stretch)
  for _, dx in ipairs({1, 4, 11, 14}) do rect(img, x0 + dx, 15, 1, 4, ORANGE2) end
  rect(img, x0, 6 - stretch, 16, 9 + stretch, ORANGE)
  rect(img, x0, 14, 16, 1, ORANGE2)
end

-- Trabalhando: Clawd digitando atrás de um notebook
newSheet({180, 180, 180, 180}, function(img, f)
  rect(img, 4, 3, 16, 9, ORANGE)
  rect(img, 4, 11, 16, 1, ORANGE2)
  if f == 4 then
    rect(img, 8, 7, 1, 1, EYE); rect(img, 15, 7, 1, 1, EYE)
  else
    rect(img, 8, 6, 1, 2, EYE); rect(img, 15, 6, 1, 2, EYE)
  end
  local g = (f % 2 == 1) and GLOW or GLOW2
  rect(img, 6, 10, 12, 1, g)
  rect(img, 5, 11, 14, 6, LID)
  rect(img, 5, 11, 14, 1, LID_HI)
  rect(img, 11, 13, 2, 2, (f % 2 == 1) and ORANGE or ORANGE2)
  rect(img, 3, 17, 18, 2, BASE)
  local lUp = (f == 1 or f == 3)
  rect(img, 2, lUp and 9 or 10, 3, 2, ORANGE)
  rect(img, 19, lUp and 10 or 9, 3, 2, ORANGE)
end, "clawd_working")

-- Parado: em pé, piscando de vez em quando e bocejando
--  1 olhos abertos | 2 piscada | 3 abertos | 4 olhos fechando + boca pequena
--  5-6 bocejo grande (corpo estica, braços sobem) | 7 boca pequena | 8 abertos | 9 piscada | 10 abertos
local idleDur = {1400, 120, 1600, 220, 450, 700, 220, 1200, 120, 900}
newSheet(idleDur, function(img, f)
  local x0 = 4
  local yawnBig = (f == 5 or f == 6)
  local yawnSmall = (f == 4 or f == 7)
  local stretch = yawnBig and 1 or 0
  standing(img, x0, stretch)
  -- braços
  if yawnBig then
    rect(img, x0 - 1, 1, 1, 5, ORANGE); rect(img, x0 + 16, 1, 1, 5, ORANGE)
  else
    rect(img, x0 - 2, 10, 2, 2, ORANGE); rect(img, x0 + 16, 10, 2, 2, ORANGE)
  end
  -- olhos
  if f == 2 or f == 9 or yawnBig then
    rect(img, x0 + 3, 9, 2, 1, EYE); rect(img, x0 + 11, 9, 2, 1, EYE)
  elseif yawnSmall then
    rect(img, x0 + 4, 9, 1, 1, EYE); rect(img, x0 + 11, 9, 1, 1, EYE)
  else
    rect(img, x0 + 4, 8, 1, 2, EYE); rect(img, x0 + 11, 8, 1, 2, EYE)
  end
  -- boca
  if yawnBig then
    rect(img, x0 + 6, 10, 4, 3, MOUTH)
  elseif yawnSmall then
    rect(img, x0 + 7, 11, 2, 1, MOUTH)
  end
end, "clawd_idle")

-- Aguardando resposta: em pé, olhando para o lado, com "!?" piscando
local waitDur = {350, 350, 350, 350, 120, 350}
newSheet(waitDur, function(img, f)
  local x0 = 1
  standing(img, x0, 0)
  rect(img, x0 - 1, 10, 1, 2, ORANGE)        -- braço esquerdo
  rect(img, x0 + 16, 9, 2, 2, ORANGE)        -- braço direito levantado
  -- olhos olhando para cima/direita (quadro 5 = piscada)
  if f == 5 then
    rect(img, x0 + 4, 9, 2, 1, EYE); rect(img, x0 + 11, 9, 2, 1, EYE)
  else
    rect(img, x0 + 5, 8, 1, 2, EYE); rect(img, x0 + 12, 8, 1, 2, EYE)
  end
  -- "!?" saltitando
  local dy = (f % 2 == 0) and 1 or 0
  rect(img, 19, 1 + dy, 1, 4, BANG)          -- !
  rect(img, 19, 6 + dy, 1, 1, BANG)
  rect(img, 21, 1 + dy, 3, 1, QUEST)         -- ?
  rect(img, 23, 2 + dy, 1, 2, QUEST)
  rect(img, 22, 4 + dy, 1, 1, QUEST)
  rect(img, 22, 6 + dy, 1, 1, QUEST)
end, "clawd_waiting")

-- Dormindo: Clawd deitado, respirando, com Zzz
newSheet({180, 180, 180, 180}, function(img, f)
  local bob = (f == 2 or f == 3) and 1 or 0
  for _, x in ipairs({4, 7, 14, 17}) do rect(img, x, 16, 1, 3, ORANGE2) end
  rect(img, 3, 7 + bob, 16, 9 - bob, ORANGE)
  rect(img, 3, 15, 16, 1, ORANGE2)
  rect(img, 1, 11 + bob, 2, 2, ORANGE)
  rect(img, 19, 11 + bob, 2, 2, ORANGE)
  rect(img, 7, 11 + bob, 2, 1, EYE)
  rect(img, 13, 11 + bob, 2, 1, EYE)
  local spots = { {19, 5}, {20, 0} }
  local show = { {1}, {1, 2}, {2}, {} }
  for _, k in ipairs(show[f]) do zGlyph(img, spots[k][1], spots[k][2]) end
end, "clawd_sleeping")

-- Ícone do app (.ico 48x48): o Clawd parado, centralizado num quadro 24x24 e ampliado 2x
do
  local spr = Sprite(24, 24, ColorMode.RGB)
  local img = spr.cels[1].image
  local x0 = 4
  for _, dx in ipairs({1, 4, 11, 14}) do rect(img, x0 + dx, 17, 1, 4, ORANGE2) end
  rect(img, x0, 8, 16, 9, ORANGE)
  rect(img, x0, 16, 16, 1, ORANGE2)
  rect(img, x0 - 2, 12, 2, 2, ORANGE); rect(img, x0 + 16, 12, 2, 2, ORANGE)
  rect(img, x0 + 4, 10, 1, 2, EYE); rect(img, x0 + 11, 10, 1, 2, EYE)
  spr:saveAs(app.fs.joinPath(outDir, "clawd_icon.aseprite"))
  spr:resize(48, 48)
  spr:saveCopyAs(app.fs.joinPath(assetsDir, "clawd.ico"))
  spr:close()
end
