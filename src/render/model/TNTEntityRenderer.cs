using BlockGame.GL;
using BlockGame.GL.vertexformats;
using BlockGame.main;
using BlockGame.util;
using BlockGame.world;
using BlockGame.world.block;
using BlockGame.world.entity;
using Molten;

namespace BlockGame.render.model;

public class TNTEntityRenderer : EntityRenderer<TNTEntity> {
    private readonly XList<BlockVertexTinted> vertices = [];
    private readonly StreamingVAO<BlockVertexTinted> vao;

    public TNTEntityRenderer() {
        vao = new StreamingVAO<BlockVertexTinted>();
        vao.bind();
        vao.setSize(Face.MAX_FACES * 4);
    }

    public void render(MatrixStack mat, Entity e, float scale, double interp) {
        if (e is not TNTEntity tnt) {
            return;
        }

        var fuse = tnt.fuse - (float)interp;

        // blink, twice as fast in the last second
        var period = fuse < 60 ? 10 : 20;
        var dark = (int)float.Max(fuse, 0) % period < period / 2;
        var tint = dark ? new Color((byte)110, (byte)110, (byte)110, (byte)255) : new Color((byte)255, (byte)255, (byte)255, (byte)255);

        var l = tnt.getRenderLight();

        vertices.Clear();
        Game.graphics.tex(0, Game.textures.blockTexture);
        Game.blockRenderer.renderBlock(Block.TNT, 0, Vector3I.Zero, vertices, lightOverride:l, tintOverride:tint);

        if (vertices.Count == 0) {
            return;
        }

        mat.push();

        // swell up right before it blows
        var t = 1 - float.Clamp(fuse / 20f, 0, 1);
        var s = 1 + t * t * 0.25f;
        mat.scale(s, s, s);
        mat.translate(-0.5f, 0, -0.5f);

        vao.bind();
        Game.renderer.bindQuad();
        vao.upload(vertices.AsSpan());

        Game.graphics.instantTextureShader.use();

        var idt = Game.graphics.idt;
        idt.model(mat);
        idt.view(Game.camera.getViewMatrix(interp));
        idt.proj(Game.camera.getProjectionMatrix());
        idt.applyMat();

        vao.render();

        mat.pop();
    }
}