using System;using System.Windows;using System.Windows.Controls;using System.Windows.Media;using System.Windows.Media.Animation;using System.Windows.Shapes;
namespace MechMindExportTool {public partial class Tool {
 Canvas ambientGlassLayer;Ellipse[] ambientGlassPools;
 void UpdateAmbientGlass(){
  if(ambientGlassLayer==null){
   ambientGlassLayer=new Canvas{Name="GzcAmbientBackdrop",IsHitTestVisible=false,ClipToBounds=true};Grid.SetColumnSpan(ambientGlassLayer,2);Grid.SetRowSpan(ambientGlassLayer,8);Panel.SetZIndex(ambientGlassLayer,-1);E<Grid>("MainLayout").Children.Insert(0,ambientGlassLayer);
   ambientGlassPools=new Ellipse[3];for(int i=0;i<3;i++){var pool=new Ellipse{IsHitTestVisible=false,CacheMode=new BitmapCache()};ambientGlassPools[i]=pool;ambientGlassLayer.Children.Add(pool);}
   ambientGlassLayer.SizeChanged+=(s,e)=>PositionAmbientGlass();window.StateChanged+=(s,e)=>AnimateAmbientGlass();
  }
  ambientGlassLayer.Visibility=pageMaterial=="glass"?Visibility.Visible:Visibility.Collapsed;
  // A tinted foundation stays legible even when DWM is inactive or a remote session has no backdrop.
  var foundation=GzcTheme.Dark?Color.FromRgb(43,60,75):Color.FromRgb(237,247,252);foundation.A=glassTarget=="desktop"&&GzcDesktopGlass.Available?(byte)Math.Round(118-65*glassTransparency):(byte)255;ambientGlassLayer.Background=new SolidColorBrush(foundation);
  var colors=GzcTheme.Dark?new[]{Color.FromRgb(30,151,164),Color.FromRgb(100,133,191),Color.FromRgb(183,140,97)}:new[]{Color.FromRgb(70,167,190),Color.FromRgb(118,162,212),Color.FromRgb(211,179,132)};
  for(int i=0;i<3;i++){var color=colors[i];color.A=GzcTheme.Dark?(byte)22:(byte)18;var brush=new RadialGradientBrush();brush.GradientStops.Add(new GradientStop(color,0));color.A=0;brush.GradientStops.Add(new GradientStop(color,1));brush.Freeze();ambientGlassPools[i].Fill=brush;}
  PositionAmbientGlass();AnimateAmbientGlass();
 }
 void PositionAmbientGlass(){if(ambientGlassPools==null)return;double w=Math.Max(700,ambientGlassLayer.ActualWidth),h=Math.Max(550,ambientGlassLayer.ActualHeight);double[] x={.10,.55,.75},y={-.24,.40,.70};for(int i=0;i<3;i++){ambientGlassPools[i].Width=Math.Min(1000,w*.82);ambientGlassPools[i].Height=Math.Min(820,h*.95);Canvas.SetLeft(ambientGlassPools[i],w*x[i]-w*.16);Canvas.SetTop(ambientGlassPools[i],h*y[i]);}}
 void AnimateAmbientGlass(){if(ambientGlassPools==null)return;bool moving=pageMaterial=="glass"&&pressFeedback&&appearanceIntensity>0&&window.WindowState!=WindowState.Minimized&&RenderCapability.Tier>=0x20000;for(int i=0;i<3;i++){var transform=new TranslateTransform();ambientGlassPools[i].RenderTransform=transform;if(!moving)continue;var drift=new DoubleAnimation(-22*(i+1)*appearanceIntensity,22*(i+1)*appearanceIntensity,TimeSpan.FromSeconds(15+i*3)){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever};Timeline.SetDesiredFrameRate(drift,24);transform.BeginAnimation(TranslateTransform.XProperty,drift);}}
}}
