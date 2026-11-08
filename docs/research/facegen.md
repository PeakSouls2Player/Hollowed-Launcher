# DS3 faces: FaceGen

DS3 builds player faces with the FaceGen SDK. The launcher reshapes its face parts the same way (`FaceGenControls`,
`FaceMorph` in `src/DSCollection.Launcher.Model/Models/FaceGen.cs`).

## Files

- `facegen\facegen.fgbnd.dcx` (BND4): `si.ctl` (controls), `face.tri/.egm/.egt/.bmp/.flver`, `eye.tri/.egm`.
- Each FaceGen part's `parts\fg_a_XXXX.partsbnd.dcx` holds `FG_A_XXXX.egm` (morphs), `.tri` (FaceGen mesh),
  `.flver2tri` (FLVER vertex to tri mapping, packed) next to the FLVER. Face `FG_A_01xx`, eyes `15xx/16xx`, brows `20xx`,
  beards `30xx`. Hair (`HR_A_*`) has no morphs.

## Formats

- `si.ctl` "FRCTL001": u32 geometry basis version, u32 texture basis version, u32 counts GS 50, GA 30, TS 50, TA 0.
  Then four lists (GS, GA, TS, TA): u32 count, per control `float[n]` (unit vector) + u32 length + label.
  DS3: 61 GS ("Brow Ridge - high / low" ..), 26 GA, 36 TS, 0 TA. Then per race group (5, identical) four blocks of
  `float[50] + offset`: GS age (offset 29.7 years), GS gender, TS age, TS gender. More data follows (not used).
- `.egm` "FREGM002": u32 vertices, u32 symmetric (50), u32 asymmetric (30), u32 basis version, padding to 0x40; then per
  morph `float scale` + `int16[3 * vertices]`.
- `.tri` "FRTRI003": u32 vertices, triangles, quads, labelled vertices, labelled surface points, texture coords,
  extension, labelled/stat morphs..., padding to 0x40; then `float[3]` vertices, `int[3]` triangles, `int[4]` quads.
  Same model space as the FLVER, X mirrored against the launcher's.

## Save and params

- FaceParam row (176 bytes used): 9 parts x 4 (id + RGB), decal 4, body scales 7, **47 age, 48 gender, 49/50
  caricature, 51..111 the 61 shape sliders, 112..147 the 36 texture sliders, 148..173 the 26 asymmetry sliders**.
  The repo's FaceParam.xml paramdef lists 8 parts and 5 body scales, so its field names past byte 28 are off.
- Save FACE block +0x72..+0xF0 = FaceParam bytes 47..173 (Michael's slot 0 equals Commoner, row 1000).
- FaceRangeParam rows 1 (min) and 2 (max): 146 floats in its own layout (9 parts x 4, decal 4, body 5, age 45,
  gender 46, caricature 47/48, shape 49..109, texture 110..145). Sliders -10..10 (some reversed), age 15..60.
  Value = min + (max - min) * byte / 255.

## Building a face

From the mean face (zero coefficients), each shape slider in turn is set as a FaceGen linear control (move along its
unit vector until the control reads the value), then the age control (with its offset). The stored sliders are not
consistent with one coefficient vector (least-squares residual 6-20), so they are independent settings applied in turn,
not readings. Checked offline on all 20 origins: distinct, natural faces (coefficient norms 10-19). Not applied yet:
gender (offset 32 does not fit a -4..4 range), caricature (constant in every origin), the texture sliders (face.egt).
