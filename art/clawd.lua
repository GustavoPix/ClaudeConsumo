-- Gera os sprites do Clawd (trabalhando / dormindo) no Aseprite.
-- Uso: aseprite -b --script-param art=<pasta art> --script-param assets=<pasta Assets> --script clawd.lua

local W, H = 24, 20
local outDir = app.params["art"]
local assetsDir = app.params["assets"]

local function rgba(r, g, b, a) return app.pixelColor.rgba(r, g, b, a or 255) end
local ORANGE  = rgba(217, 119, 87)
local ORANGE2 = rgba(190, 98, 70)    -- sombra
local EYE     = rgba(35, 24, 20)
local LID     = rgba(150, 156, 166)
local LID_HI  = rgba(196, 201, 209)
local BASE    = rgba(78, 82, 90)
local GLOW    = rgba(255, 214, 160)
local GLOW2   = rgba(255, 170, 110)
local ZCOL    = rgba(200, 215, 255)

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

local function newSheet(frames, drawFn, name)
  local spr = Sprite(W, H, ColorMode.RGB)
  for i = 2, frames do spr:newEmptyFrame() end
  local layer = spr.layers[1]
  for i = 1, frames do
    local cel = spr:newCel(layer, i)
    drawFn(cel.image, i)
    spr.frames[i].duration = 0.18
  end
  spr:saveAs(app.fs.joinPath(outDir, name .. ".aseprite"))
  app.command.ExportSpriteSheet {
    ui = false, askOverwrite = false,
    type = SpriteSheetType.HORIZONTAL,
    textureFilename = app.fs.joinPath(assetsDir, name .. ".png"),
  }
  spr:close()
end

-- Trabalhando: Clawd digitando atrás de um notebook
newSheet(4, function(img, f)
  -- corpo
  rect(img, 4, 3, 16, 9, ORANGE)
  rect(img, 4, 11, 16, 1, ORANGE2)
  -- olhos (olhando para a tela); frame 4 = piscada
  if f == 4 then
    rect(img, 8, 7, 1, 1, EYE); rect(img, 15, 7, 1, 1, EYE)
  else
    rect(img, 8, 6, 1, 2, EYE); rect(img, 15, 6, 1, 2, EYE)
  end
  -- brilho da tela no rosto
  local g = (f % 2 == 1) and GLOW or GLOW2
  rect(img, 6, 10, 12, 1, g)
  -- tampa do notebook (vista de tras) e base
  rect(img, 5, 11, 14, 6, LID)
  rect(img, 5, 11, 14, 1, LID_HI)
  rect(img, 11, 13, 2, 2, (f % 2 == 1) and ORANGE or ORANGE2) -- logo
  rect(img, 3, 17, 18, 2, BASE)
  -- bracos digitando (alternando)
  local lUp = (f == 1 or f == 3)
  rect(img, 2, lUp and 9 or 10, 3, 2, ORANGE)
  rect(img, 19, lUp and 10 or 9, 3, 2, ORANGE)
end, "clawd_working")

-- Dormindo: Clawd deitado, respirando, com Zzz
newSheet(4, function(img, f)
  local bob = (f == 2 or f == 3) and 1 or 0
  -- pernas
  for _, x in ipairs({4, 7, 14, 17}) do rect(img, x, 16, 1, 3, ORANGE2) end
  -- corpo
  rect(img, 3, 7 + bob, 16, 9 - bob, ORANGE)
  rect(img, 3, 15, 16, 1, ORANGE2)
  -- bracos
  rect(img, 1, 11 + bob, 2, 2, ORANGE)
  rect(img, 19, 11 + bob, 2, 2, ORANGE)
  -- olhos fechados
  rect(img, 7, 11 + bob, 2, 1, EYE)
  rect(img, 13, 11 + bob, 2, 1, EYE)
  -- Zzz subindo
  local spots = { {19, 5}, {20, 0} }
  local show = { {1}, {1, 2}, {2}, {} }
  for _, k in ipairs(show[f]) do zGlyph(img, spots[k][1], spots[k][2]) end
end, "clawd_sleeping")
