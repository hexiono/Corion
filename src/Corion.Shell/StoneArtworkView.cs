using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>The music player's scene: the album cover cut into a stone slab, and him drumming along while it plays.</summary>
internal sealed class StoneArtworkView : Viewbox, IDisposable
{
    private static readonly Brush Slab = CorionStyledWindow.Frozen("#5E564D"), SlabEdge = CorionStyledWindow.Frozen("#332E29"), Hide = CorionStyledWindow.Frozen("#D9C4A0"), Carved = CorionStyledWindow.Frozen("#3C362F");
    private readonly CaveStage stage;
    private ImageBrush? cover;
    internal ImageSource? Artwork => cover?.ImageSource;
    internal bool IsSpinning => stage.Moving;

    internal StoneArtworkView()
    {
        Stretch = Stretch.Uniform;
        stage = new CaveStage(414, 190, 172, Draw) { ManScale = .74, Moving = false };
        var wall = new Border { Width = 414, Height = 190, CornerRadius = new CornerRadius(14), Background = stage.Background };
        stage.Background = null; wall.Child = stage; Child = wall;
    }

    internal void SetArtwork(ImageSource? image) { cover = image is null ? null : new ImageBrush(image) { Stretch = Stretch.UniformToFill }; stage.Redraw(); }
    internal void SetSpinning(bool playing) { if (stage.Moving != playing) stage.Moving = playing; }

    private void Draw(CaveStage scene)
    {
        scene.Children.Add(new Path { Data = Geometry.Parse("M0,172 C100,168 260,176 414,172 L414,190 L0,190 Z"), Fill = CaveStage.Dark });
        // The slab leans a little; the cover sits in a cut square.
        var slab = new Canvas { Width = 160, Height = 164, RenderTransformOrigin = new Point(.5, 1), RenderTransform = new RotateTransform(-2.5) };
        slab.Children.Add(new Path { Data = Geometry.Parse("M10,14 L46,3 L112,7 L150,2 L157,48 L153,112 L158,162 L4,163 L8,104 L2,58 Z"), Fill = Slab, Stroke = SlabEdge, StrokeThickness = 3, StrokeLineJoin = PenLineJoin.Round });
        slab.Children.Add(new Path { Data = Geometry.Parse("M14,40 l10,14 l-4,16 M148,120 l-8,12 l5,12 M120,10 l6,8"), Stroke = SlabEdge, StrokeThickness = 1.6 });
        var cut = new Border { Width = 116, Height = 116, Background = cover as Brush ?? Carved, BorderBrush = SlabEdge, BorderThickness = new Thickness(3) };
        Canvas.SetLeft(cut, 22); Canvas.SetTop(cut, 22); slab.Children.Add(cut);
        if (cover is null) slab.Children.Add(new Path { Data = Geometry.Parse("M66,104 a11,9 0 1 1 8,-9 L74,58 L104,50 L104,90 a11,9 0 1 1 -8,-9"), Stroke = CaveStage.Ochre, StrokeThickness = 5 });
        slab.Children.Add(new Path { Data = Geometry.Parse("M44,150 q8,-6 16,0 t16,0 t16,0 t16,0"), Stroke = CaveStage.Ochre, StrokeThickness = 2.4, Opacity = .8 });
        scene.Add(slab, 26, 10);

        // Drum: a hollow log with a hide pulled over it. He strikes on the beat and the hide rings.
        var beat = scene.Two % 6; var hit = scene.Moving && beat is 1 or 4;
        scene.Add(new Path { Data = Geometry.Parse("M6,10 L10,52 Q38,62 66,52 L70,10 Z"), Fill = CaveMan.Wood, Stroke = SlabEdge, StrokeThickness = 2 }, 308, 120);
        scene.Add(new Path { Data = Geometry.Parse("M14,18 L24,50 L34,20 L44,52 L54,20 L62,48"), Stroke = Hide, StrokeThickness = 2 }, 308, 120);
        scene.Add(new System.Windows.Shapes.Ellipse { Width = 66, Height = hit ? 13 : 17, Fill = Hide, Stroke = SlabEdge, StrokeThickness = 2 }, 313, hit ? 124 : 121);
        if (hit) scene.Add(new Path { Data = Geometry.Parse("M0,16 Q4,4 0,-8 M12,18 Q18,2 12,-14 M86,16 Q82,4 86,-8 M74,18 Q68,2 74,-14"), Stroke = CaveStage.Ochre, StrokeThickness = 2 }, 303, 98);
        scene.Man(!scene.Moving ? CavePoses.Stand(CaveTool.None) : beat switch { 0 or 3 => CavePoses.Kneel(150, 10, CaveTool.Stone), 1 or 4 => CavePoses.Kneel(70, 40, CaveTool.Stone), _ => CavePoses.Kneel(110, 20, CaveTool.Stone) }, 276);
        if (!scene.Moving) return;
        // Notes as painted marks, drifting up the wall.
        for (var k = 0; k < 3; k++)
        {
            var life = (scene.Tick / 30.0 + k / 3.0) % 1;
            scene.Add(new Path { Data = Geometry.Parse("M0,18 a5,4 0 1 1 4,-4 L4,0 L10,3"), Stroke = CaveStage.Cream, StrokeThickness = 2.2, Opacity = 1 - life }, 208 + k * 18 + Math.Sin(life * 6 + k) * 8, 96 - life * 78);
        }
    }

    public void Dispose() { stage.Moving = false; cover = null; stage.Redraw(); }
}
