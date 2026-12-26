using System.Numerics;
using BlockGame.GL;
using BlockGame.main;
using BlockGame.util;
using BlockGame.world;
using BlockGame.world.entity;
using Silk.NET.OpenGL.Legacy;

namespace BlockGame.render.model;

public class HumanModel : EntityModel {

    public const int xs = 48;
    public const int ys = 32;


    public readonly Cube head = new Cube().pos(0, 20, 0).off(-4, 0, -4).ext(8, 8, 8).tex(0, 0).gen(xs, ys);
    public readonly Cube body = new Cube().pos(0, 20, 0).off(-3, -10, -1.5f).ext(6, 10, 3).tex(12, 16).gen(xs, ys);
    // same with the arms lol
    // centre of the arm should be at the shoulder!!
    public readonly Cube rightArm = new Cube().pos(4.5f, 20, 0f).off(-1.5f, -14, -1.5f).ext(3, 12, 3).tex(32, 16).mirror().gen(xs, ys);
    public readonly Cube leftArm = new Cube().pos(-4.5f, 20, 0f).off(-1.5f, -14, -1.5f).ext(3, 12, 3).tex(32, 16).gen(xs, ys);
    // the legs should be positioned at the hips!! so the rotation works properly
    public readonly Cube rightLeg = new Cube().pos(1.5f, 10, 0f).off(-1.5f, -10, -1.5f).ext(3, 10, 3).tex(0, 16).mirror().gen(xs, ys);
    public readonly Cube leftLeg = new Cube().pos(-1.5f, 10, 0f).off(-1.5f, -10, -1.5f).ext(3, 10, 3).tex(0, 16).gen(xs, ys);

    // body overlay: 0.25 overhang on every side. the texture is drawn for 7x11x4, so shrink with inf to keep the UVs. unwrap at (0,0) -> 22x15 px.
    // UVs are generated lazily from the real texture size so the png can be any size
    public readonly Cube chest = new Cube().pos(0, 20, 0).off(-3.5f, -10.5f, -2f).ext(7, 11, 4).inf(-0.25f).tex(0, 0);
    // chestplate png is 34x28: body at (0,0), arms at (22,15), legs front at (4,15) and back at (15,15)
    // top 10px of the arms, 12x13 px unwrap at (22,15), shared by both.
    // 0.22 overhang on every side, just under the chest's 0.25 so the two don't z-fight at the shoulder
    public readonly Cube rightSleeve = new Cube().off(-1.5f, -12, -1.5f).ext(3, 10, 3).inf(0.22f).tex(22, 15).mirror();
    public readonly Cube leftSleeve = new Cube().off(-1.5f, -12, -1.5f).ext(3, 10, 3).inf(0.22f).tex(22, 15);
    // front + back of the legs, moves with them. 7x10 px per side, each leg gets one half (3.5px) so it lines up with the body above.
    // 0.22 overhang except in the middle where the two halves meet, also stays just under the chest
    public readonly Cube rightSkirt = new Cube().off(-1.5f, -10, -1.72f).ext(3.22f, 10, 3.44f);
    public readonly Cube leftSkirt = new Cube().off(-1.72f, -10, -1.72f).ext(3.22f, 10, 3.44f);
    // boots: leg-sized, 0.15 overhang on the sides, only 0.03 vertically so they don't sink into the ground (0 would z-fight with the sole). own texture, 12x13 unwrap at (0,0)
    public readonly Cube rightBoot = new Cube().off(-1.5f, -10, -1.5f).ext(3, 10, 3).inf(0.15f, 0.03f, 0.15f).tex(0, 0).mirror();
    public readonly Cube leftBoot = new Cube().off(-1.5f, -10, -1.5f).ext(3, 10, 3).inf(0.15f, 0.03f, 0.15f).tex(0, 0);
    // helmet: head-sized (8x8x8), 0.25 overhang on every side. own texture, 32x16 unwrap at (0,0)
    public readonly Cube helmet = new Cube().off(-4, 0, -4).ext(8, 8, 8).inf(0.25f).tex(0, 0);
    // last texture size the armour UVs were generated for
    private int hw, hh, cw, ch, bw, bh;

    public bool armRaise = false;
    public bool sneaking = false;

    /** worn armour model textures, null = slot empty. set by the renderer each frame */
    public BTexture2D? htex;
    public BTexture2D? ctex;
    public BTexture2D? btex;

    public override void render(MatrixStack mat, Entity e, float apos, float aspeed, float scale, double interp) {
        var tex = Game.textures.human;
        if (e is Player player && player.skinTex != null) {
            tex = player.skinTex;
        } else if (e is Player && e != Game.player) {
            // no skin sent, don't put ours on them
            tex = Game.textures.defSkin;
        }
        Game.graphics.tex(0, tex);

        // calculate interpolated rotations
        var interpRot = e.interpRot(interp);
        var interpBodyRot = e.interpBodyRot(interp);

        // calculate head rotation relative to body (includes up/down look)
        var headRotX = interpRot.X - interpBodyRot.X; // pitch diff
        var headRotY = interpRot.Y - interpBodyRot.Y; // yaw diff


        // SNEAKING CODE
        if (sneaking) {
            head.position.Y = 17f;
            rightArm.position.Y = 19f;
            leftArm.position.Y = 19f;

            rightLeg.position.Y = 9;
            leftLeg.position.Y = 9;

            // move legs back
            rightLeg.position.Z = -4f;
            leftLeg.position.Z = -4f;

            body.position.Y = 18f;
            body.rotation.X = 20f;
        } else {
            head.position.Y = 20;
            rightArm.position.Y = 22;
            leftArm.position.Y = 22;


            rightLeg.position.Y = 10;
            leftLeg.position.Y = 10;

            rightLeg.position.Z = 0;
            leftLeg.position.Z = 0;

            body.position.Y = 20;
            body.rotation.X = 0;
        }




        // calculate animation
        float cs = aspeed;
        float ar = MathF.Sin(apos * 10) * 30f * cs * Meth.phiF;
        float lr = MathF.Sin(apos * 10) * 25f * cs * Meth.phiF;

        // get swing animation progress
        var swingProgress = (float)e.getSwingProgress(interp);

        var sinSwing = float.Sin(swingProgress * MathF.PI * 2f);
        var sinSwingSqrt = -float.Sin(float.Sqrt(swingProgress) * MathF.PI * 2f);
        var cosSwing = -float.Sin(swingProgress * MathF.PI);
        var cosSwingSqrt = -float.Sin(float.Sqrt(swingProgress) * MathF.PI);

        // apply swing animation to right arm (main hand)
        const int n = 60;
        var rasX = cosSwingSqrt * n / 2f;
        var rasY = cosSwing * 360;
        var rasZ = sinSwingSqrt * n / -3f;

        var off = armRaise ? -10 : 0;
        var sneakArmRotX = sneaking ? 5f : 0f;
        
        head.rotation = new Vector3(0, headRotY, 0);
        body.rotation = new Vector3(body.rotation.X, rasX / 2f, body.rotation.Z);

        // if swinging, don't rot
        var par = ar;
        ar = swingProgress > 0 ? 0 : ar;

        // blend walking animation with swing animation for right arm
        rightArm.rotation = new Vector3(ar + rasX + off + sneakArmRotX, 0, rasZ);

        ar = par;

        var lpos = leftArm.position;
        var rpos = rightArm.position;
        // offset arms to avoid clipping into body when swinging
        rightArm.position = new Vector3(rightArm.position.X, rightArm.position.Y, 0 + (rasX * (1 / 15f)));
        leftArm.position = new Vector3(leftArm.position.X, leftArm.position.Y, 0 + (rasX * 0.04f));
        leftArm.rotation = new Vector3(-ar + sneakArmRotX, rasX * 0.5f, 0);
        rightLeg.rotation = new Vector3(-lr, 0, 0);
        leftLeg.rotation = new Vector3(lr, 0, 0);
        
        var ide = EntityRenderers.ide;
        head.xfrender(ide, mat, scale);
        body.xfrender(ide, mat, scale);
        rightArm.xfrender(ide, mat, scale);
        leftArm.xfrender(ide, mat, scale);
        rightLeg.xfrender(ide, mat, scale);
        leftLeg.xfrender(ide, mat, scale);

        // each armour piece has its own texture -> flush the skin batch per piece, rebind skin after for the caller's end()
        if (htex != null) {
            if (hw != htex.width || hh != htex.height) {
                hw = htex.width;
                hh = htex.height;
                helmet.gen(hw, hh);
            }

            helmet.position = head.position;
            helmet.rotation = head.rotation;

            bind(ide, htex);
            helmet.xfrender(ide, mat, scale);
        }

        if (ctex != null) {
            if (cw != ctex.width || ch != ctex.height) {
                cw = ctex.width;
                ch = ctex.height;
                chest.gen(cw, ch);
                rightSleeve.gen(cw, ch);
                leftSleeve.gen(cw, ch);
                // +X is on the left when looking at the front, on the right when looking at the back
                rightSkirt.genFB(cw, ch, 4, 18.5f, 15, 3.5f, 10);
                leftSkirt.genFB(cw, ch, 7.5f, 15, 15, 3.5f, 10);
            }

            chest.position = body.position;
            chest.rotation = body.rotation;
            rightSleeve.position = rightArm.position;
            rightSleeve.rotation = rightArm.rotation;
            leftSleeve.position = leftArm.position;
            leftSleeve.rotation = leftArm.rotation;
            rightSkirt.position = rightLeg.position;
            rightSkirt.rotation = rightLeg.rotation;
            leftSkirt.position = leftLeg.position;
            leftSkirt.rotation = leftLeg.rotation;

            bind(ide, ctex);
            chest.xfrender(ide, mat, scale);
            rightSleeve.xfrender(ide, mat, scale);
            leftSleeve.xfrender(ide, mat, scale);
            rightSkirt.xfrender(ide, mat, scale);
            leftSkirt.xfrender(ide, mat, scale);
        }

        if (btex != null) {
            if (bw != btex.width || bh != btex.height) {
                bw = btex.width;
                bh = btex.height;
                rightBoot.gen(bw, bh);
                leftBoot.gen(bw, bh);
            }

            rightBoot.position = rightLeg.position;
            rightBoot.rotation = rightLeg.rotation;
            leftBoot.position = leftLeg.position;
            leftBoot.rotation = leftLeg.rotation;

            bind(ide, btex);
            rightBoot.xfrender(ide, mat, scale);
            leftBoot.xfrender(ide, mat, scale);
        }

        if (htex != null || ctex != null || btex != null) {
            bind(ide, tex);
        }

        // restore arm positions
        leftArm.position = lpos;
        rightArm.position = rpos;
    }

    /** flush what's batched so far and continue with another texture */
    private static void bind(FastInstantDrawEntity ide, BTexture2D t) {
        ide.end();
        Game.graphics.tex(0, t);
        ide.begin(PrimitiveType.Quads);
    }
}