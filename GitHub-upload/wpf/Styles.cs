using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace VietDang.VTool.Wpf
{
    internal static class Glyph
    {
        internal const string Mouse = "\uE962", Paste = "\uE77F", Settings = "\uE713", List = "\uE8FD", Timer = "\uE916";
        internal const string Keyboard = "\uE92E", Add = "\uE710", Edit = "\uE70F", Delete = "\uE74D", Copy = "\uE8C8";
        internal const string Rename = "\uE8AC", Up = "\uE74A", Down = "\uE74B", Info = "\uE946", Play = "\uE768";
        internal const string Pause = "\uE769", Stop = "\uE71A", Clear = "\uE894", Target = "\uE81D", Checklist = "\uE9D5";
        internal const string Apps = "\uE71D", App = "\uECAA", OpenFile = "\uE8E5", Flash = "\uE945", Power = "\uE7E8";
        internal const string Sync = "\uE895", Save = "\uE74E", Folder = "\uE8B7", Repeat = "\uE8EE";
        internal const string Puzzle = "\uEA86", Word = "\uE8A5", Excel = "\uE8EF", Download = "\uE896";
        internal const string Heart = "\uEB51", Check = "\uE73E", Search = "\uE721", Close = "\uE711", OpenNew = "\uE8A7";
        internal const string ChevronDown = "\uE70D", ChevronUp = "\uE70E", ChevronRight = "\uE76C", Print = "\uE749", Gauge = "\uEC4A";
    }

    internal static class Ui
    {
        // Every shared colour has a light and a dark value. Two copies of each:
        // - the Ui.X brush, set straight on elements in code: never frozen, so switching the theme recolours it in place;
        // - a resource "Ui.X" for Styles and templates (they freeze what they hold, and so does the app's resource
        //   dictionary), reached through DynamicResource / Dyn() and replaced by a new brush when the theme changes.
        private sealed class ToneEntry { internal SolidColorBrush Brush; internal Color Light, Dark; internal Color Now { get { return Ui.Dark ? Dark : Light; } } }
        private static readonly System.Collections.Generic.List<ToneEntry> Tones = new System.Collections.Generic.List<ToneEntry>();
        private static readonly System.Collections.Generic.Dictionary<object, ToneEntry> Named = new System.Collections.Generic.Dictionary<object, ToneEntry>();

        internal static readonly SolidColorBrush WindowBg = Tone("WindowBg", 0xF3F5F9, 0x07080D);
        internal static readonly SolidColorBrush Surface = Tone("Surface", 0xFFFFFF, 0x13141C);
        internal static readonly SolidColorBrush Subtle = Tone("Subtle", 0xF8FAFC, 0x1A1B25);
        internal static readonly SolidColorBrush Border = Tone("Border", 0xE2E8F0, 0x272833);
        internal static readonly SolidColorBrush Strong = Tone("Strong", 0xCBD5E1, 0x3D3E4A);
        internal static readonly SolidColorBrush Divider = Tone("Divider", 0xEEF2F6, 0x1F2029);
        internal static readonly SolidColorBrush Text = Tone("Text", 0x0F172A, 0xF4F0E8);
        internal static readonly SolidColorBrush Body = Tone("Body", 0x334155, 0xC9C6CF);
        internal static readonly SolidColorBrush Muted = Tone("Muted", 0x5A6A80, 0x9A97A2);
        internal static readonly SolidColorBrush Faint = Tone("Faint", 0x94A3B8, 0x6B6977);

        internal static readonly SolidColorBrush ToggleOff = Tone("ToggleOff", 0x8391A7, 0x6E6F82);

        internal static readonly SolidColorBrush Blue = Tone("Blue", 0x2563EB, 0x5B9BFF);
        internal static readonly SolidColorBrush BlueDark = Tone("BlueDark", 0x1D4ED8, 0x3B82F6);
        internal static readonly SolidColorBrush BlueSoft = Tone("BlueSoft", 0xEFF6FF, 0x172442);
        internal static readonly SolidColorBrush BlueTint = Tone("BlueTint", 0xDBEAFE, 0x1E3155);
        internal static readonly SolidColorBrush BlueLine = Tone("BlueLine", 0xBFDBFE, 0x2A4A80);
        internal static readonly SolidColorBrush Navy = Tone("Navy", 0x1E40AF, 0xA8C8FF);

        internal static readonly SolidColorBrush Green = Tone("Green", 0x15803D, 0x4ADE80);
        internal static readonly SolidColorBrush GreenDark = Tone("GreenDark", 0x166534, 0x22C55E);
        internal static readonly SolidColorBrush GreenBright = Tone("GreenBright", 0x15803D, 0x4ADE80);
        internal static readonly SolidColorBrush GreenSoft = Tone("GreenSoft", 0xF0FDF4, 0x12291E);
        internal static readonly SolidColorBrush GreenLine = Tone("GreenLine", 0xBBF7D0, 0x1F5133);

        internal static readonly SolidColorBrush Red = Tone("Red", 0xC81E1E, 0xFF7D8C);
        internal static readonly SolidColorBrush RedSoft = Tone("RedSoft", 0xFEF2F2, 0x2E1519);
        internal static readonly SolidColorBrush RedLine = Tone("RedLine", 0xFECACA, 0x5A2730);

        internal static readonly SolidColorBrush Amber = Tone("Amber", 0xB45309, 0xFFB26B);
        internal static readonly SolidColorBrush AmberSoft = Tone("AmberSoft", 0xFFFBEB, 0x2E2212);
        internal static readonly SolidColorBrush AmberLine = Tone("AmberLine", 0xFDE68A, 0x5C4520);

        internal static readonly FontFamily Sans = new FontFamily("Segoe UI");
        internal static readonly FontFamily Mono = Sans; // one font across the app; Segoe UI digits are already fixed-width
        internal static readonly FontFamily IconFont = DetectIconFont();

        internal static readonly DropShadowEffect CardShadow = FreezeShadow(0.055, 8, 2);
        internal static readonly DropShadowEffect FloatShadow = FreezeShadow(0.08, 16, 4);

        private static ResourceDictionary _resources;
        internal static ResourceDictionary Resources
        {
            get { return _resources ?? (_resources = BuildResources()); }
        }

        internal static bool Dark { get; private set; }
        internal static bool Motion { get { return SystemParameters.ClientAreaAnimation; } } // off when Windows "Animation effects" is off
        internal static event Action ThemeChanged;   // for colours drawn in code, such as animated toggles

        private static Color Rgb(int rgb) { return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb); }

        private static SolidColorBrush Tone(string name, int light, int dark)
        {
            var entry = new ToneEntry { Light = Rgb(light), Dark = Rgb(dark) };
            entry.Brush = new SolidColorBrush(entry.Now);
            Tones.Add(entry);
            Named["Ui." + name] = entry;
            return entry.Brush;
        }

        private static SolidColorBrush Resource(ToneEntry entry) { var brush = new SolidColorBrush(entry.Now); brush.Freeze(); return brush; }

        // A reference that follows the theme, for Setters and templates (they would freeze a brush passed directly).
        internal static DynamicResourceExtension Dyn(string name) { return new DynamicResourceExtension("Ui." + name); }

        internal static void ApplyTheme(bool dark)
        {
            Dark = dark;
            foreach (ToneEntry t in Tones) t.Brush.Color = t.Now;
            if (_resources != null) foreach (var pair in Named) _resources[pair.Key] = Resource(pair.Value);
            if (Application.Current != null) foreach (Window w in Application.Current.Windows) DarkTitleBar(w);
            if (ThemeChanged != null) ThemeChanged();
        }

        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        private static bool _titleBarHooked;

        // Windows draws the title bar; ask it for the dark one (attribute 20, or 19 on builds before 20H1).
        private static void DarkTitleBar(Window window)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int on = Dark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, 20, ref on, 4) != 0) DwmSetWindowAttribute(hwnd, 19, ref on, 4);
        }

        // Every window, dialogs included, gets the right title bar as it opens.
        internal static void HookTitleBars()
        {
            if (_titleBarHooked) return;
            _titleBarHooked = true;
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, e) => DarkTitleBar((Window)s)));
        }

        private static DropShadowEffect FreezeShadow(double opacity, double blur, double depth)
        {
            var shadow = new DropShadowEffect
            {
                Color = Color.FromRgb(15, 23, 42),
                Opacity = opacity,
                BlurRadius = blur,
                ShadowDepth = depth,
                Direction = 270
            };
            shadow.Freeze();
            return shadow;
        }

        private static FontFamily DetectIconFont()
        {
            foreach (string name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets", "Segoe UI Symbol" })
            {
                foreach (FontFamily ff in Fonts.SystemFontFamilies)
                    if (string.Equals(ff.Source, name, StringComparison.OrdinalIgnoreCase))
                        return new FontFamily(name);
            }
            return new FontFamily("Segoe UI Symbol");
        }

        private static ResourceDictionary BuildResources()
        {
            const string xaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>

    <!-- Keyboard focus: WPF's own dotted black line cannot be seen on the dark theme -->
    <Style x:Key='FocusRing' TargetType='{x:Type Control}'>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='{x:Type Control}'>
                    <Border Margin='-4' CornerRadius='11' BorderThickness='2' BorderBrush='{DynamicResource Ui.Blue}'/>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Tick box: the Windows one stays white on the dark theme -->
    <Style TargetType='{x:Type CheckBox}'>
        <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRing}'/>
        <Setter Property='Foreground' Value='#334155'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='{x:Type CheckBox}'>
                    <StackPanel Orientation='Horizontal' Background='Transparent'>
                        <Border x:Name='Box' Width='16' Height='16' CornerRadius='4' BorderThickness='1' Background='#FFFFFF' BorderBrush='#64748B' VerticalAlignment='Center'>
                            <Path x:Name='Mark' Data='M 3,7 L 6,10 L 11,4' Stroke='White' StrokeThickness='1.8' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round' Visibility='Collapsed'/>
                        </Border>
                        <ContentPresenter x:Name='Label' Margin='7,0,0,0' VerticalAlignment='Center' RecognizesAccessKey='False'/>
                    </StackPanel>
                    <ControlTemplate.Triggers>
                        <Trigger Property='Content' Value='{x:Null}'>
                            <Setter TargetName='Label' Property='Visibility' Value='Collapsed'/>
                            <Setter Property='AutomationProperties.Name' Value='{Binding ToolTip, RelativeSource={RelativeSource Self}}'/>
                        </Trigger>
                        <Trigger Property='IsMouseOver' Value='True'>
                            <Setter TargetName='Box' Property='BorderBrush' Value='#2563EB'/>
                        </Trigger>
                        <Trigger Property='IsChecked' Value='True'>
                            <Setter TargetName='Box' Property='Background' Value='#2563EB'/>
                            <Setter TargetName='Box' Property='BorderBrush' Value='#2563EB'/>
                            <Setter TargetName='Mark' Property='Visibility' Value='Visible'/>
                        </Trigger>
                        <Trigger Property='IsChecked' Value='{x:Null}'>
                            <Setter TargetName='Box' Property='Background' Value='#2563EB'/>
                            <Setter TargetName='Box' Property='BorderBrush' Value='#2563EB'/>
                            <Setter TargetName='Mark' Property='Visibility' Value='Visible'/>
                            <Setter TargetName='Mark' Property='Data' Value='M 3.5,7 L 10.5,7'/>
                        </Trigger>
                        <Trigger Property='IsEnabled' Value='False'>
                            <Setter Property='Opacity' Value='0.5'/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Thin Windows 11 Fluent ScrollBar -->
    <Style TargetType='{x:Type ScrollBar}'>
        <Setter Property='Stylus.IsFlicksEnabled' Value='False'/>
        <Setter Property='Background' Value='Transparent'/>
        <Setter Property='Width' Value='10'/>
        <Setter Property='MinWidth' Value='10'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='{x:Type ScrollBar}'>
                    <Grid x:Name='Bg' Background='Transparent' SnapsToDevicePixels='True'>
                        <Track x:Name='PART_Track' IsDirectionReversed='True'>
                            <Track.DecreaseRepeatButton>
                                <RepeatButton Command='ScrollBar.PageUpCommand' Opacity='0' Focusable='False'/>
                            </Track.DecreaseRepeatButton>
                            <Track.Thumb>
                                <Thumb>
                                    <Thumb.Template>
                                        <ControlTemplate TargetType='{x:Type Thumb}'>
                                            <Border x:Name='ThumbBar' Margin='2,1,2,1' CornerRadius='3' Background='#CBD5E1'/>
                                            <ControlTemplate.Triggers>
                                                <Trigger Property='IsMouseOver' Value='True'>
                                                    <Setter TargetName='ThumbBar' Property='Background' Value='#94A3B8'/>
                                                    <Setter TargetName='ThumbBar' Property='Margin' Value='1,1,1,1'/>
                                                    <Setter TargetName='ThumbBar' Property='CornerRadius' Value='4'/>
                                                </Trigger>
                                                <Trigger Property='IsDragging' Value='True'>
                                                    <Setter TargetName='ThumbBar' Property='Background' Value='#64748B'/>
                                                    <Setter TargetName='ThumbBar' Property='Margin' Value='1,1,1,1'/>
                                                    <Setter TargetName='ThumbBar' Property='CornerRadius' Value='4'/>
                                                </Trigger>
                                            </ControlTemplate.Triggers>
                                        </ControlTemplate>
                                    </Thumb.Template>
                                </Thumb>
                            </Track.Thumb>
                            <Track.IncreaseRepeatButton>
                                <RepeatButton Command='ScrollBar.PageDownCommand' Opacity='0' Focusable='False'/>
                            </Track.IncreaseRepeatButton>
                        </Track>
                    </Grid>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
        <Style.Triggers>
            <Trigger Property='Orientation' Value='Horizontal'>
                <Setter Property='Width' Value='Auto'/>
                <Setter Property='MinWidth' Value='0'/>
                <Setter Property='Height' Value='10'/>
                <Setter Property='MinHeight' Value='10'/>
                <Setter Property='Template'>
                    <Setter.Value>
                        <ControlTemplate TargetType='{x:Type ScrollBar}'>
                            <Grid Background='Transparent' SnapsToDevicePixels='True'>
                                <Track x:Name='PART_Track' IsDirectionReversed='False'>
                                    <Track.DecreaseRepeatButton>
                                        <RepeatButton Command='ScrollBar.PageLeftCommand' Opacity='0' Focusable='False'/>
                                    </Track.DecreaseRepeatButton>
                                    <Track.Thumb>
                                        <Thumb>
                                            <Thumb.Template>
                                                <ControlTemplate TargetType='{x:Type Thumb}'>
                                                    <Border x:Name='ThumbBar' Margin='1,2,1,2' CornerRadius='3' Background='#CBD5E1'/>
                                                    <ControlTemplate.Triggers>
                                                        <Trigger Property='IsMouseOver' Value='True'>
                                                            <Setter TargetName='ThumbBar' Property='Background' Value='#94A3B8'/>
                                                            <Setter TargetName='ThumbBar' Property='Margin' Value='1,1,1,1'/>
                                                            <Setter TargetName='ThumbBar' Property='CornerRadius' Value='4'/>
                                                        </Trigger>
                                                        <Trigger Property='IsDragging' Value='True'>
                                                            <Setter TargetName='ThumbBar' Property='Background' Value='#64748B'/>
                                                        </Trigger>
                                                    </ControlTemplate.Triggers>
                                                </ControlTemplate>
                                            </Thumb.Template>
                                        </Thumb>
                                    </Track.Thumb>
                                    <Track.IncreaseRepeatButton>
                                        <RepeatButton Command='ScrollBar.PageRightCommand' Opacity='0' Focusable='False'/>
                                    </Track.IncreaseRepeatButton>
                                </Track>
                            </Grid>
                        </ControlTemplate>
                    </Setter.Value>
                </Setter>
            </Trigger>
        </Style.Triggers>
    </Style>

    <!-- GPU-Animated ToggleSwitch (snaps on initial load, GPU-animates on click via FluentToggle) -->
    <Style x:Key='ToggleSwitch' TargetType='{x:Type CheckBox}'>
        <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRing}'/>
        <Setter Property='Cursor' Value='Hand'/>
        <Setter Property='VerticalAlignment' Value='Center'/>
        <Setter Property='FontFamily' Value='Segoe UI'/>
        <Setter Property='FontSize' Value='12.5'/>
        <Setter Property='Foreground' Value='#334155'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='{x:Type CheckBox}'>
                    <StackPanel Orientation='Horizontal' VerticalAlignment='Center' Background='Transparent'>
                        <!-- No 1px border of the same colour: border and fill would each anti-alias the curve and leave a dark seam. -->
                        <Border x:Name='PART_Track' Width='40' Height='22' CornerRadius='11' BorderThickness='0'>
                            <Border.Background><SolidColorBrush Color='#CBD5E1'/></Border.Background>
                            <Border.BorderBrush><SolidColorBrush Color='#CBD5E1'/></Border.BorderBrush>
                            <Ellipse x:Name='PART_Knob' Width='16' Height='16' Fill='White' HorizontalAlignment='Left' Margin='3,0,0,0'>
                                <Ellipse.RenderTransform>
                                    <TranslateTransform x:Name='PART_KnobX' X='0'/>
                                </Ellipse.RenderTransform>
                                <Ellipse.Effect>
                                    <DropShadowEffect Color='#0F172A' Opacity='0.18' BlurRadius='3' ShadowDepth='1' Direction='270'/>
                                </Ellipse.Effect>
                            </Ellipse>
                        </Border>
                        <ContentPresenter x:Name='Label' Margin='9,0,0,0' VerticalAlignment='Center' RecognizesAccessKey='False'/>
                    </StackPanel>
                    <ControlTemplate.Triggers>
                        <Trigger Property='Content' Value='{x:Null}'>
                            <Setter TargetName='Label' Property='Visibility' Value='Collapsed'/>
                        </Trigger>
                        <Trigger Property='IsEnabled' Value='False'>
                            <Setter Property='Opacity' Value='0.5'/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Reusable Fluent Buttons -->
    <Style x:Key='SecondaryButton' TargetType='{x:Type Button}'>
        <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRing}'/>
        <Setter Property='Background' Value='#FFFFFF'/>
        <Setter Property='Foreground' Value='#334155'/>
        <Setter Property='BorderBrush' Value='#E2E8F0'/>
        <Setter Property='BorderThickness' Value='1'/>
        <Setter Property='Padding' Value='12,0'/>
        <Setter Property='Height' Value='32'/>
        <Setter Property='FontFamily' Value='Segoe UI Semibold'/>
        <Setter Property='FontSize' Value='12.5'/>
        <Setter Property='Cursor' Value='Hand'/>
        <Setter Property='SnapsToDevicePixels' Value='True'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='{x:Type Button}'>
                    <!-- The border colour is a solid layer under the fill (Bd only holds it for the triggers):
                         a separate 1px border and fill each anti-alias their rounded edge and leave a dark, jagged seam. -->
                    <Border CornerRadius='7' Background='{Binding BorderBrush, ElementName=Bd}'>
                        <Border x:Name='Bd' Margin='{TemplateBinding BorderThickness}' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                                CornerRadius='6' Padding='{TemplateBinding Padding}'>
                            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='False'/>
                        </Border>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property='IsMouseOver' Value='True'>
                            <Setter TargetName='Bd' Property='Background' Value='#F8FAFC'/>
                            <Setter TargetName='Bd' Property='BorderBrush' Value='#CBD5E1'/>
                        </Trigger>
                        <Trigger Property='IsPressed' Value='True'>
                            <Setter TargetName='Bd' Property='Background' Value='#F1F5F9'/>
                        </Trigger>
                        <Trigger Property='IsEnabled' Value='False'>
                            <Setter TargetName='Bd' Property='Background' Value='#F8FAFC'/>
                            <Setter TargetName='Bd' Property='BorderBrush' Value='#E2E8F0'/>
                            <Setter Property='Foreground' Value='#94A3B8'/>
                            <Setter Property='Cursor' Value='Arrow'/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key='PrimaryButton' TargetType='{x:Type Button}' BasedOn='{StaticResource SecondaryButton}'>
        <Setter Property='Background' Value='#2563EB'/>
        <Setter Property='Foreground' Value='White'/>
        <Setter Property='BorderBrush' Value='#2563EB'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='{x:Type Button}'>
                    <Border CornerRadius='7' Background='{Binding BorderBrush, ElementName=Bd}'>
                        <Border x:Name='Bd' Margin='{TemplateBinding BorderThickness}' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                                CornerRadius='6' Padding='{TemplateBinding Padding}'>
                            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='False'/>
                        </Border>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property='IsMouseOver' Value='True'>
                            <Setter TargetName='Bd' Property='Background' Value='#1D4ED8'/>
                            <Setter TargetName='Bd' Property='BorderBrush' Value='#1D4ED8'/>
                        </Trigger>
                        <Trigger Property='IsPressed' Value='True'>
                            <Setter TargetName='Bd' Property='Background' Value='#1E40AF'/>
                        </Trigger>
                        <Trigger Property='IsEnabled' Value='False'>
                            <Setter TargetName='Bd' Property='Background' Value='#F8FAFC'/>
                            <Setter TargetName='Bd' Property='BorderBrush' Value='#E2E8F0'/>
                            <Setter Property='Foreground' Value='#94A3B8'/>
                            <Setter Property='Cursor' Value='Arrow'/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key='SuccessButton' TargetType='{x:Type Button}' BasedOn='{StaticResource PrimaryButton}'>
        <Setter Property='Background' Value='#15803D'/>
        <Setter Property='BorderBrush' Value='#15803D'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='{x:Type Button}'>
                    <Border CornerRadius='7' Background='{Binding BorderBrush, ElementName=Bd}'>
                        <Border x:Name='Bd' Margin='{TemplateBinding BorderThickness}' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                                CornerRadius='6' Padding='{TemplateBinding Padding}'>
                            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='False'/>
                        </Border>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property='IsMouseOver' Value='True'>
                            <Setter TargetName='Bd' Property='Background' Value='#166534'/>
                            <Setter TargetName='Bd' Property='BorderBrush' Value='#166534'/>
                        </Trigger>
                        <Trigger Property='IsPressed' Value='True'>
                            <Setter TargetName='Bd' Property='Background' Value='#14532D'/>
                        </Trigger>
                        <Trigger Property='IsEnabled' Value='False'>
                            <Setter TargetName='Bd' Property='Background' Value='#F8FAFC'/>
                            <Setter TargetName='Bd' Property='BorderBrush' Value='#E2E8F0'/>
                            <Setter Property='Foreground' Value='#94A3B8'/>
                            <Setter Property='Cursor' Value='Arrow'/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key='DangerButton' TargetType='{x:Type Button}' BasedOn='{StaticResource SecondaryButton}'>
        <Setter Property='Background' Value='#FFFFFF'/>
        <Setter Property='Foreground' Value='#C81E1E'/>
        <Setter Property='BorderBrush' Value='#FECACA'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='{x:Type Button}'>
                    <Border CornerRadius='7' Background='{Binding BorderBrush, ElementName=Bd}'>
                        <Border x:Name='Bd' Margin='{TemplateBinding BorderThickness}' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                                CornerRadius='6' Padding='{TemplateBinding Padding}'>
                            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='False'/>
                        </Border>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property='IsMouseOver' Value='True'>
                            <Setter TargetName='Bd' Property='Background' Value='#FEF2F2'/>
                            <Setter TargetName='Bd' Property='BorderBrush' Value='#FCA5A5'/>
                        </Trigger>
                        <Trigger Property='IsPressed' Value='True'>
                            <Setter TargetName='Bd' Property='Background' Value='#FEE2E2'/>
                        </Trigger>
                        <Trigger Property='IsEnabled' Value='False'>
                            <Setter TargetName='Bd' Property='Background' Value='#F8FAFC'/>
                            <Setter TargetName='Bd' Property='BorderBrush' Value='#E2E8F0'/>
                            <Setter Property='Foreground' Value='#94A3B8'/>
                            <Setter Property='Cursor' Value='Arrow'/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key='DangerSolidButton' TargetType='{x:Type Button}' BasedOn='{StaticResource PrimaryButton}'>
        <Setter Property='Background' Value='#DC2626'/>
        <Setter Property='BorderBrush' Value='#DC2626'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='{x:Type Button}'>
                    <Border CornerRadius='7' Background='{Binding BorderBrush, ElementName=Bd}'>
                        <Border x:Name='Bd' Margin='{TemplateBinding BorderThickness}' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                                CornerRadius='6' Padding='{TemplateBinding Padding}'>
                            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='False'/>
                        </Border>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property='IsMouseOver' Value='True'>
                            <Setter TargetName='Bd' Property='Background' Value='#B91C1C'/>
                            <Setter TargetName='Bd' Property='BorderBrush' Value='#B91C1C'/>
                        </Trigger>
                        <Trigger Property='IsPressed' Value='True'>
                            <Setter TargetName='Bd' Property='Background' Value='#991B1B'/>
                        </Trigger>
                        <Trigger Property='IsEnabled' Value='False'>
                            <Setter TargetName='Bd' Property='Background' Value='#F8FAFC'/>
                            <Setter TargetName='Bd' Property='BorderBrush' Value='#E2E8F0'/>
                            <Setter Property='Foreground' Value='#94A3B8'/>
                            <Setter Property='Cursor' Value='Arrow'/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Always an icon alone, so screen readers get its tooltip as the name -->
    <Style x:Key='GhostIconButton' TargetType='{x:Type Button}'>
        <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRing}'/>
        <Setter Property='AutomationProperties.Name' Value='{Binding ToolTip, RelativeSource={RelativeSource Self}}'/>
        <Setter Property='Background' Value='Transparent'/>
        <Setter Property='Foreground' Value='#64748B'/>
        <Setter Property='BorderThickness' Value='0'/>
        <Setter Property='Width' Value='28'/>
        <Setter Property='Height' Value='28'/>
        <Setter Property='Cursor' Value='Hand'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='{x:Type Button}'>
                    <Border x:Name='Bd' Background='{TemplateBinding Background}' CornerRadius='6'>
                        <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property='IsMouseOver' Value='True'>
                            <Setter TargetName='Bd' Property='Background' Value='#EEF2F6'/>
                            <Setter Property='Foreground' Value='#0F172A'/>
                        </Trigger>
                        <Trigger Property='IsEnabled' Value='False'>
                            <Setter Property='Opacity' Value='0.35'/>
                            <Setter Property='Cursor' Value='Arrow'/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Fluent Input TextBox -->
    <Style x:Key='FluentTextBox' TargetType='{x:Type TextBox}'>
        <Setter Property='Background' Value='#FFFFFF'/>
        <Setter Property='Foreground' Value='#0F172A'/>
        <Setter Property='CaretBrush' Value='#0F172A'/>
        <Setter Property='SelectionBrush' Value='#2563EB'/>
        <Setter Property='BorderBrush' Value='#CBD5E1'/>
        <Setter Property='BorderThickness' Value='1'/>
        <Setter Property='Padding' Value='10,6'/>
        <Setter Property='FontFamily' Value='Segoe UI'/>
        <Setter Property='FontSize' Value='12.5'/>
        <Setter Property='VerticalContentAlignment' Value='Center'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='{x:Type TextBox}'>
                    <Border x:Name='Bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                            BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='7' SnapsToDevicePixels='True'>
                        <ScrollViewer x:Name='PART_ContentHost' Margin='0' VerticalAlignment='Center'/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property='IsMouseOver' Value='True'>
                            <Setter TargetName='Bd' Property='BorderBrush' Value='#94A3B8'/>
                        </Trigger>
                        <Trigger Property='IsKeyboardFocused' Value='True'>
                            <Setter TargetName='Bd' Property='BorderBrush' Value='#2563EB'/>
                            <Setter TargetName='Bd' Property='BorderThickness' Value='1.5'/>
                        </Trigger>
                        <Trigger Property='IsEnabled' Value='False'>
                            <Setter TargetName='Bd' Property='Background' Value='#F8FAFC'/>
                            <Setter Property='Foreground' Value='#94A3B8'/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Fluent ComboBox -->
    <Style x:Key='FluentComboBox' TargetType='{x:Type ComboBox}'>
        <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRing}'/>
        <Setter Property='Background' Value='#FFFFFF'/>
        <Setter Property='Foreground' Value='#0F172A'/>
        <Setter Property='BorderBrush' Value='#CBD5E1'/>
        <Setter Property='BorderThickness' Value='1'/>
        <Setter Property='Height' Value='32'/>
        <Setter Property='Padding' Value='10,0,28,0'/>
        <Setter Property='FontFamily' Value='Segoe UI'/>
        <Setter Property='FontSize' Value='12.5'/>
        <Setter Property='VerticalContentAlignment' Value='Center'/>
        <Setter Property='Cursor' Value='Hand'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='{x:Type ComboBox}'>
                    <Grid SnapsToDevicePixels='True'>
                        <ToggleButton x:Name='ToggleButton' Focusable='False' IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}' ClickMode='Press'>
                            <ToggleButton.Template>
                                <ControlTemplate TargetType='{x:Type ToggleButton}'>
                                    <Border x:Name='Bd' Background='#FFFFFF' BorderBrush='#CBD5E1' BorderThickness='1' CornerRadius='7'>
                                        <Grid>
                                            <Path Data='M 0 0 L 4 4 L 8 0' Stroke='#64748B' StrokeThickness='1.5' StrokeStartLineCap='Round' StrokeEndLineCap='Round'
                                                  HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,10,0'/>
                                        </Grid>
                                    </Border>
                                    <ControlTemplate.Triggers>
                                        <Trigger Property='IsMouseOver' Value='True'>
                                            <Setter TargetName='Bd' Property='BorderBrush' Value='#94A3B8'/>
                                            <Setter TargetName='Bd' Property='Background' Value='#F8FAFC'/>
                                        </Trigger>
                                        <Trigger Property='IsChecked' Value='True'>
                                            <Setter TargetName='Bd' Property='BorderBrush' Value='#2563EB'/>
                                        </Trigger>
                                        <Trigger Property='IsEnabled' Value='False'>
                                            <Setter TargetName='Bd' Property='Background' Value='#F8FAFC'/>
                                            <Setter TargetName='Bd' Property='BorderBrush' Value='#E2E8F0'/>
                                        </Trigger>
                                    </ControlTemplate.Triggers>
                                </ControlTemplate>
                            </ToggleButton.Template>
                        </ToggleButton>
                        <ContentPresenter IsHitTestVisible='False' Content='{TemplateBinding SelectionBoxItem}'
                                          ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'
                                          Margin='{TemplateBinding Padding}' VerticalAlignment='Center' HorizontalAlignment='Left'/>
                        <Popup x:Name='Popup' Placement='Bottom' IsOpen='{TemplateBinding IsDropDownOpen}' AllowsTransparency='True' Focusable='False' PopupAnimation='Fade'>
                            <Border Margin='0,4,0,0' MinWidth='{TemplateBinding ActualWidth}' MaxHeight='{TemplateBinding MaxDropDownHeight}'
                                    Background='#FFFFFF' BorderBrush='#CBD5E1' BorderThickness='1' CornerRadius='8' Padding='4'>
                                <Border.Effect>
                                    <DropShadowEffect Color='#0F172A' Opacity='0.12' BlurRadius='12' ShadowDepth='3' Direction='270'/>
                                </Border.Effect>
                                <ScrollViewer VerticalScrollBarVisibility='Auto'>
                                    <StackPanel IsItemsHost='True'/>
                                </ScrollViewer>
                            </Border>
                        </Popup>
                    </Grid>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
        <Setter Property='ItemContainerStyle'>
            <Setter.Value>
                <Style TargetType='{x:Type ComboBoxItem}'>
                    <Setter Property='Padding' Value='8,6'/>
                    <Setter Property='Cursor' Value='Hand'/>
                    <Setter Property='Template'>
                        <Setter.Value>
                            <ControlTemplate TargetType='{x:Type ComboBoxItem}'>
                                <Border x:Name='Bd' Background='Transparent' CornerRadius='5' Padding='{TemplateBinding Padding}'>
                                    <ContentPresenter/>
                                </Border>
                                <ControlTemplate.Triggers>
                                    <Trigger Property='IsHighlighted' Value='True'>
                                        <Setter TargetName='Bd' Property='Background' Value='#EFF6FF'/>
                                        <Setter Property='Foreground' Value='#1E40AF'/>
                                    </Trigger>
                                    <Trigger Property='IsSelected' Value='True'>
                                        <Setter TargetName='Bd' Property='Background' Value='#DBEAFE'/>
                                        <Setter Property='Foreground' Value='#1E40AF'/>
                                        <Setter Property='FontWeight' Value='SemiBold'/>
                                    </Trigger>
                                </ControlTemplate.Triggers>
                            </ControlTemplate>
                        </Setter.Value>
                    </Setter>
                </Style>
            </Setter.Value>
        </Setter>
    </Style>
</ResourceDictionary>";
            var resources = (ResourceDictionary)XamlReader.Parse(ThemeXaml(xaml));

            // Plain controls and dialogs (no style of their own) follow the theme too.
            var textBox = new Style(typeof(TextBox));
            textBox.Setters.Add(new Setter(Control.ForegroundProperty, Dyn("Text")));
            textBox.Setters.Add(new Setter(TextBoxBase.CaretBrushProperty, Dyn("Text")));
            textBox.Setters.Add(new Setter(TextBoxBase.SelectionBrushProperty, Dyn("Blue")));
            textBox.Setters.Add(new Setter(Control.BackgroundProperty, Dyn("Surface")));
            textBox.Setters.Add(new Setter(Control.BorderBrushProperty, Dyn("Strong")));
            resources[typeof(TextBox)] = textBox;
            // Default list and tree selection colours come from SystemColors; give them the app's tint in both themes.
            Named[SystemColors.HighlightBrushKey] = Named["Ui.BlueTint"];
            Named[SystemColors.HighlightTextBrushKey] = Named["Ui.Text"];
            Named[SystemColors.InactiveSelectionHighlightBrushKey] = Named["Ui.BlueSoft"];
            Named[SystemColors.InactiveSelectionHighlightTextBrushKey] = Named["Ui.Text"];
            foreach (var pair in Named) resources[pair.Key] = Resource(pair.Value);
            var window = new Style(typeof(Window));
            window.Setters.Add(new Setter(Control.ForegroundProperty, Dyn("Text")));
            window.Setters.Add(new Setter(Control.BackgroundProperty, Dyn("WindowBg")));
            resources[typeof(Window)] = window;
            return resources;
        }

        // Light value → dark value for every colour written in the XAML above, per role (Bg/Bd/Fg).
        // The light values are the originals, so the light theme looks exactly as before.
        private static readonly string[] XamlDark =
        {
            "Bg.CBD5E1=3D3E4A", "Bg.94A3B8=55566A", "Bg.64748B=6E6F82", "Bg.FFFFFF=1A1B25", "Bg.F8FAFC=22232E", "Bg.F1F5F9=2A2B37",
            "Bg.2563EB=2F6FE4", "Bg.1D4ED8=2A67DB", "Bg.1E40AF=2560D0", "Bg.15803D=15803D", "Bg.166534=12743A", "Bg.14532D=136F35",
            "Bg.FEF2F2=3A1C22", "Bg.FEE2E2=4A2129", "Bg.DC2626=DC2626", "Bg.B91C1C=C92222", "Bg.991B1B=B91C1C",
            "Bg.EEF2F6=262733", "Bg.EFF6FF=1B2740", "Bg.DBEAFE=213A68",
            "Bd.E2E8F0=2E2F3A", "Bd.CBD5E1=3D3E4A", "Bd.94A3B8=5C5D6B", "Bd.64748B=9A97A2", "Bd.2563EB=2F6FE4", "Bd.1D4ED8=2A67DB", "Bd.15803D=15803D",
            "Bd.166534=12743A", "Bd.FECACA=5A2730", "Bd.FCA5A5=7A3340", "Bd.DC2626=DC2626", "Bd.B91C1C=C92222",
            "Fg.334155=C9C6CF", "Fg.94A3B8=6B6977", "Fg.C81E1E=FF7D8C", "Fg.64748B=9A97A2", "Fg.0F172A=F4F0E8", "Fg.1E40AF=A8C8FF"
        };

        // Turns each '#RRGGBB' brush in the XAML into a DynamicResource of a light/dark tone.
        private static string ThemeXaml(string xaml)
        {
            var dark = new System.Collections.Generic.Dictionary<string, int>();
            foreach (string pair in XamlDark) dark[pair.Substring(0, pair.IndexOf('='))] = int.Parse(pair.Substring(pair.IndexOf('=') + 1), NumberStyles.HexNumber);
            Func<string, string, string> key = (property, hex) =>
            {
                string role = property == "Foreground" || property == "Stroke" || property == "CaretBrush" ? "Fg" : property == "BorderBrush" ? "Bd" : "Bg";
                string name = role + "." + hex.Substring(1).ToUpperInvariant();
                if (!Named.ContainsKey("Ui.Th." + name))
                {
                    int light = int.Parse(hex.Substring(1), NumberStyles.HexNumber), d;
                    if (!dark.TryGetValue(name, out d)) throw new InvalidOperationException("Chưa có màu tối cho " + name);
                    Tone("Th." + name, light, d);
                }
                return "{DynamicResource Ui.Th." + name + "}";
            };
            xaml = System.Text.RegularExpressions.Regex.Replace(xaml, @"Property='(\w+)' Value='(#[0-9A-Fa-f]{6})'",
                m => "Property='" + m.Groups[1].Value + "' Value='" + key(m.Groups[1].Value, m.Groups[2].Value) + "'");
            return System.Text.RegularExpressions.Regex.Replace(xaml, @"\b(Background|BorderBrush|Foreground|Fill|Stroke)='(#[0-9A-Fa-f]{6})'",
                m => m.Groups[1].Value + "='" + key(m.Groups[1].Value, m.Groups[2].Value) + "'");
        }

        private static readonly Geometry PrinterShape = FreezeGeometry(
            "M4.5,5.5 V1.5 H11.5 V5.5 M4.5,11.5 H2.5 A1,1 0 0 1 1.5,10.5 V6.5 A1,1 0 0 1 2.5,5.5 H13.5 A1,1 0 0 1 14.5,6.5 V10.5 A1,1 0 0 1 13.5,11.5 H11.5 M4.5,9.5 H11.5 V14.5 H4.5 Z");
        private static Geometry FreezeGeometry(string data) { Geometry g = Geometry.Parse(data); g.Freeze(); return g; }

        // The font's printer glyph turns ragged at small sizes, so it is drawn as lines instead.
        // A TextBlock still, so its Foreground recolours it like any other icon.
        internal static TextBlock PrinterIcon(double size, Brush foreground = null)
        {
            // Small sizes stay on the drawing's own 16px grid: scaling it down to 13-15px blurs every line.
            double box = Math.Max(16, size);
            var lines = new System.Windows.Shapes.Path { Data = PrinterShape, StrokeThickness = box > 16 ? 1.3 : 1, StrokeLineJoin = PenLineJoin.Round };
            var canvas = new Canvas { Width = 16, Height = 16 };
            canvas.Children.Add(lines);
            var icon = new TextBlock { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, LineHeight = box };
            if (foreground != null) icon.Foreground = foreground;
            lines.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") { Source = icon });
            icon.Inlines.Add(new System.Windows.Documents.InlineUIContainer(new Viewbox { Width = box, Height = box, Child = canvas }) { BaselineAlignment = BaselineAlignment.Center });
            return icon;
        }

        internal static TextBlock Icon(string glyph, double size = 14, Brush foreground = null)
        {
            if (glyph == Glyph.Print) return PrinterIcon(size, foreground ?? Body);
            return new TextBlock
            {
                Text = glyph,
                FontFamily = IconFont,
                FontSize = size,
                Foreground = foreground ?? Body,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
        }

        internal static Button MakeButton(string text, string glyph, string styleKey, double height = 32, double minWidth = 0)
        {
            var btn = new Button
            {
                Style = (Style)Resources[styleKey],
                Height = height,
                MinWidth = minWidth
            };
            SetButtonContent(btn, text, glyph);
            return btn;
        }

        internal static void SetButtonContent(Button btn, string text, string glyph, UIElement customIcon = null)
        {
            if (customIcon == null && glyph == Glyph.Print) customIcon = PrinterIcon(13); // takes the button's text colour
            if (customIcon == null && string.IsNullOrEmpty(glyph))
            {
                btn.Content = text;
                return;
            }
            if (string.IsNullOrEmpty(text))
            {
                btn.Padding = new Thickness(0);
                btn.Width = btn.Height + 2;
                btn.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, new System.Windows.Data.Binding("ToolTip") { Source = btn });
                btn.Content = customIcon ?? (UIElement)new TextBlock
                {
                    Text = glyph,
                    FontFamily = IconFont,
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                return;
            }
            var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (customIcon != null)
            {
                FrameworkElement fe = customIcon as FrameworkElement;
                if (fe != null) fe.Margin = new Thickness(0, 0, 7, 0);
                stack.Children.Add(customIcon);
            }
            else if (!string.IsNullOrEmpty(glyph))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = glyph,
                    FontFamily = IconFont,
                    FontSize = 13,
                    Margin = new Thickness(0, 0, 7, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            stack.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            btn.Content = stack;
        }

        internal static Border MakeCard(UIElement content = null, Thickness? padding = null, Thickness? margin = null)
        {
            return new Border
            {
                Background = Surface,
                BorderBrush = Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = padding ?? new Thickness(14, 12, 14, 12),
                Margin = margin ?? new Thickness(0),
                Effect = CardShadow,
                Child = content
            };
        }

        // The search field of the Drive tree and the print list: icon, hint, X to clear, blue outline while typing.
        internal static Border MakeSearchBox(string hint, out TextBox box)
        {
            var input = new TextBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, FontSize = 12.5, VerticalContentAlignment = VerticalAlignment.Center };
            var hintText = new TextBlock { Text = hint, Foreground = Muted, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            var clear = new Button { Style = (Style)Resources["GhostIconButton"], Content = Icon(Glyph.Close, 10, Muted), Width = 24, Height = 24, ToolTip = "Xóa từ khóa", Visibility = Visibility.Collapsed };
            var frame = new Border { Background = Subtle, BorderBrush = Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Height = 34, Padding = new Thickness(8, 0, 4, 0) };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = Icon(Glyph.Search, 12, Muted);
            Grid.SetColumn(hintText, 1); Grid.SetColumn(input, 1); Grid.SetColumn(clear, 2);
            grid.Children.Add(icon); grid.Children.Add(hintText); grid.Children.Add(input); grid.Children.Add(clear);
            frame.Child = grid;
            input.TextChanged += (s, e) =>
            {
                hintText.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                clear.Visibility = input.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            };
            input.KeyDown += (s, e) => { if (e.Key == Key.Escape && input.Text.Length > 0) { input.Clear(); e.Handled = true; } };
            clear.Click += (s, e) => { input.Clear(); input.Focus(); };
            input.GotKeyboardFocus += (s, e) => { frame.BorderBrush = Blue; frame.Background = Surface; };
            input.LostKeyboardFocus += (s, e) => { frame.BorderBrush = Border; frame.Background = Subtle; };
            box = input;
            return frame;
        }

        // Lower case without Vietnamese accents, one char per char so positions match the original text.
        internal static string Fold(string text)
        {
            var chars = new char[text.Length];
            for (int i = 0; i < text.Length; i++)
            {
                char c = char.ToLowerInvariant(text[i]);
                chars[i] = c == 'đ' ? 'd' : c.ToString().Normalize(System.Text.NormalizationForm.FormD)[0];
            }
            return new string(chars);
        }

        // Where query is in text, ignoring case and accents ("tai lieu" finds "Tài liệu"); -1 if not there.
        internal static int FindFolded(string text, string query)
        {
            return query.Length == 0 ? -1 : Fold(text).IndexOf(Fold(query), StringComparison.Ordinal);
        }

        // Text with the found part marked, as in the Drive tree.
        internal static void ShowMatch(TextBlock block, string text, string query)
        {
            int at = FindFolded(text, query);
            block.Inlines.Clear();
            if (at < 0) { block.Text = text; return; }
            if (at > 0) block.Inlines.Add(new System.Windows.Documents.Run(text.Substring(0, at)));
            block.Inlines.Add(new System.Windows.Documents.Run(text.Substring(at, query.Length)) { Background = BlueTint, FontWeight = FontWeights.SemiBold, Foreground = Navy });
            if (at + query.Length < text.Length) block.Inlines.Add(new System.Windows.Documents.Run(text.Substring(at + query.Length)));
        }

        // Wheel scrolling that glides by pixels to where the wheel points, instead of jumping by whole rows.
        internal static void SmoothScroll(Control list)
        {
            ScrollViewer.SetCanContentScroll(list, true); // keeps virtualization; ScrollUnit.Pixel makes the offsets pixels
            VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);
            ScrollViewer viewer = null;
            double target = 0;
            bool running = false;
            TimeSpan last = TimeSpan.Zero;
            EventHandler step = null;
            step = (s, e) =>
            {
                TimeSpan now = ((RenderingEventArgs)e).RenderingTime;
                double seconds = last == TimeSpan.Zero ? 1 / 60.0 : Math.Min(0.05, (now - last).TotalSeconds);
                last = now;
                if (seconds <= 0) return; // the same frame reported twice
                double gap = target - viewer.VerticalOffset;
                if (Math.Abs(gap) < 0.5)
                {
                    viewer.ScrollToVerticalOffset(target);
                    CompositionTarget.Rendering -= step;
                    running = false;
                    return;
                }
                viewer.ScrollToVerticalOffset(viewer.VerticalOffset + gap * (1 - Math.Exp(-seconds * 16))); // same speed at any refresh rate
            };
            list.PreviewMouseWheel += (s, e) =>
            {
                if (!Motion) return; // the list's own scrolling, without the glide
                if (viewer == null) viewer = FindScrollViewer(list);
                if (viewer == null || viewer.ScrollableHeight <= 0) return;
                e.Handled = true;
                double from = running ? target : viewer.VerticalOffset;
                target = Math.Max(0, Math.Min(viewer.ScrollableHeight, from - e.Delta / 120.0 * SystemParameters.WheelScrollLines * 32));
                if (running) return;
                running = true;
                last = TimeSpan.Zero;
                CompositionTarget.Rendering += step;
            };
            // Grabbing the scroll bar or the list stops the glide, so it never fights the user.
            list.PreviewMouseDown += (s, e) => { if (running) { CompositionTarget.Rendering -= step; running = false; } };
            list.Unloaded += (s, e) => { if (running) { CompositionTarget.Rendering -= step; running = false; } };
        }

        private static ScrollViewer FindScrollViewer(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                var viewer = child as ScrollViewer ?? FindScrollViewer(child);
                if (viewer != null) return viewer;
            }
            return null;
        }

        internal static Border MakeTitledCard(string glyph, string title, UIElement body, UIElement badge = null, UIElement headerRight = null, ImageSource titleImage = null, Thickness? bodyPadding = null, Thickness? margin = null)
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var header = new DockPanel { Margin = new Thickness(14, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
            if (headerRight != null)
            {
                DockPanel.SetDock(headerRight, Dock.Right);
                header.Children.Add(headerRight);
            }

            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (titleImage != null)
            {
                var img = new Image { Source = titleImage, Width = 20, Height = 20, Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                left.Children.Add(img);
            }
            else if (!string.IsNullOrEmpty(glyph))
            {
                var ic = Icon(glyph, 14, Body);
                ic.Margin = new Thickness(0, 0, 9, 0);
                left.Children.Add(ic);
            }
            left.Children.Add(new TextBlock
            {
                Text = title,
                FontFamily = Sans,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13.5,
                Foreground = Text,
                VerticalAlignment = VerticalAlignment.Center
            });
            if (badge != null)
            {
                FrameworkElement bfe = badge as FrameworkElement;
                if (bfe != null) bfe.Margin = new Thickness(10, 0, 0, 0);
                left.Children.Add(badge);
            }
            header.Children.Add(left);
            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            var line = new Border { Background = Divider, Height = 1 };
            Grid.SetRow(line, 1);
            grid.Children.Add(line);

            var bodyHost = new Border { Padding = bodyPadding ?? new Thickness(14, 12, 14, 12), Child = body };
            Grid.SetRow(bodyHost, 2);
            grid.Children.Add(bodyHost);

            return MakeCard(grid, new Thickness(0), margin);
        }

        internal static Border MakePageHeader(string glyph, string title, string subtitle, UIElement rightContent = null, UIElement customIcon = null)
        {
            var dock = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            if (rightContent != null)
            {
                DockPanel.SetDock(rightContent, Dock.Right);
                dock.Children.Add(rightContent);
            }

            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var tile = new Border
            {
                Width = 40,
                Height = 40,
                CornerRadius = new CornerRadius(9),
                Background = BlueSoft,
                Margin = new Thickness(0, 0, 12, 0),
                Child = customIcon ?? (UIElement)Icon(glyph, 18, Blue)
            };
            left.Children.Add(tile);

            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(new TextBlock
            {
                Text = title,
                FontFamily = Sans,
                FontWeight = FontWeights.SemiBold,
                FontSize = 17,
                Foreground = Text
            });
            if (!string.IsNullOrEmpty(subtitle))
            {
                titles.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    FontFamily = Sans,
                    FontSize = 11.5,
                    Foreground = Muted,
                    Margin = new Thickness(0, 1, 0, 0)
                });
            }
            left.Children.Add(titles);
            dock.Children.Add(left);

            return MakeCard(dock, new Thickness(12, 10, 14, 10), new Thickness(0, 0, 0, 10));
        }

        internal static Border MakePill(string text, SolidColorBrush bg, SolidColorBrush border, SolidColorBrush fg, bool dot = false, bool mono = false)
        {
            var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (dot)
            {
                stack.Children.Add(new Ellipse
                {
                    Width = 7,
                    Height = 7,
                    Fill = fg,
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            stack.Children.Add(new TextBlock
            {
                Text = text,
                FontFamily = mono ? Mono : Sans,
                FontWeight = FontWeights.SemiBold,
                FontSize = 11,
                Foreground = fg,
                VerticalAlignment = VerticalAlignment.Center
            });
            return new Border
            {
                Background = bg ?? Brushes.Transparent,
                BorderBrush = border ?? Brushes.Transparent,
                BorderThickness = border == null ? new Thickness(0) : new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = bg == null ? new Thickness(2, 2, 2, 2) : new Thickness(9, 3, 9, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = stack
            };
        }

        internal static void UpdatePill(Border pill, string text, SolidColorBrush bg, SolidColorBrush border, SolidColorBrush fg)
        {
            pill.Background = bg ?? Brushes.Transparent;
            pill.BorderBrush = border ?? Brushes.Transparent;
            pill.BorderThickness = border == null ? new Thickness(0) : new Thickness(1);
            var stack = (StackPanel)pill.Child;
            foreach (UIElement el in stack.Children)
            {
                Ellipse e = el as Ellipse;
                if (e != null) e.Fill = fg;
                else
                {
                    TextBlock tb = el as TextBlock;
                    if (tb != null) { tb.Text = text; tb.Foreground = fg; }
                }
            }
        }

        internal static Border MakeInfoNote(string text)
        {
            var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var ic = Icon(Glyph.Info, 13, Blue);
            ic.Margin = new Thickness(0, 0, 8, 0);
            stack.Children.Add(ic);
            stack.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                Foreground = Body,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            return new Border
            {
                Background = Subtle,
                BorderBrush = Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 6, 10, 6),
                Child = stack
            };
        }

        internal static Viewbox MakeDriveLogo(double size = 20)
        {
            var canvas = new Canvas { Width = 24, Height = 24 };
            Action<string, Color> poly = (pts, c) =>
            {
                var p = new Polygon { Fill = new SolidColorBrush(c), Points = PointCollection.Parse(pts) };
                canvas.Children.Add(p);
            };
            poly("8.5,2.5 15.5,2.5 22.8,15.2 15.8,15.2", Color.FromRgb(251, 188, 4));
            poly("8.5,2.5 12,8.6 4.7,21.3 1.2,15.2", Color.FromRgb(15, 157, 88));
            poly("8.2,15.2 22.8,15.2 19.3,21.3 4.7,21.3", Color.FromRgb(66, 133, 244));
            return new Viewbox { Width = size, Height = size, Child = canvas, Stretch = Stretch.Uniform };
        }

        // The PDF file picture the user supplied (pdf-file-type.svg, 400 × 400), one path per SVG path so none cuts a hole in another.
        private static readonly Geometry[] PdfShape = Array.ConvertAll(new[]
        {
            "M325,105H250a5,5,0,0,1-5-5V25a5,5,0,0,1,10,0V95h70a5,5,0,0,1,0,10Z",
            "M325,154.83a5,5,0,0,1-5-5V102.07L247.93,30H100A20,20,0,0,0,80,50v98.17a5,5,0,0,1-10,0V50a30,30,0,0,1,30-30H250a5,5,0,0,1,3.54,1.46l75,75A5,5,0,0,1,330,100v49.83A5,5,0,0,1,325,154.83Z",
            "M300,380H100a30,30,0,0,1-30-30V275a5,5,0,0,1,10,0v75a20,20,0,0,0,20,20H300a20,20,0,0,0,20-20V275a5,5,0,0,1,10,0v75A30,30,0,0,1,300,380Z",
            "M275,280H125a5,5,0,0,1,0-10H275a5,5,0,0,1,0,10Z",
            "M200,330H125a5,5,0,0,1,0-10h75a5,5,0,0,1,0,10Z",
            "M325,280H75a30,30,0,0,1-30-30V173.17a30,30,0,0,1,30-30h.2l250,1.66a30.09,30.09,0,0,1,29.81,30V250A30,30,0,0,1,325,280ZM75,153.17a20,20,0,0,0-20,20V250a20,20,0,0,0,20,20H325a20,20,0,0,0,20-20V174.83a20.06,20.06,0,0,0-19.88-20l-250-1.66Z",
            "M145,236h-9.61V182.68h21.84q9.34,0,13.85,4.71a16.37,16.37,0,0,1-.37,22.95,17.49,17.49,0,0,1-12.38,4.53H145Zm0-29.37h11.37q4.45,0,6.8-2.19a7.58,7.58,0,0,0,2.34-5.82,8,8,0,0,0-2.17-5.62q-2.17-2.34-7.83-2.34H145Z",
            "M183,236V182.68H202.7q10.9,0,17.5,7.71t6.6,19q0,11.33-6.8,18.95T200.55,236Zm9.88-7.85h8a14.36,14.36,0,0,0,10.94-4.84q4.49-4.84,4.49-14.41a21.91,21.91,0,0,0-3.93-13.22,12.22,12.22,0,0,0-10.37-5.41h-9.14Z",
            "M245.59,236H235.7V182.68h33.71v8.24H245.59v14.57h18.75v8H245.59Z"
        }, d => FreezeGeometry("F1 " + d)); // F1 = nonzero, as SVG fills by default
        private static readonly SolidColorBrush PdfRed = FreezeBrush(Color.FromRgb(0xFF, 0x40, 0x2F));
        private static SolidColorBrush FreezeBrush(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }

        // Red as drawn; followText paints it in the text colour of the button it sits in instead.
        internal static Viewbox MakePdfLogo(double size, bool followText = false)
        {
            var canvas = new Canvas { Width = 400, Height = 400 };
            foreach (Geometry shape in PdfShape)
            {
                var path = new System.Windows.Shapes.Path { Data = shape, Fill = PdfRed };
                if (followText) path.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Control), 1) });
                canvas.Children.Add(path);
            }
            return new Viewbox { Width = size, Height = size, Child = canvas, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        }

        private static BitmapImage _officeImage;
        internal static Image MakeOfficeLogo(double size = 20)
        {
            if (_officeImage == null)
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("VTool.OfficeSidebar.png"))
                {
                    if (s != null)
                    {
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.StreamSource = s;
                        bmp.EndInit();
                        bmp.Freeze();
                        _officeImage = bmp;
                    }
                }
            }
            var img = new Image { Source = _officeImage, Width = size, Height = size };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }

        internal static BitmapImage LoadResourceBitmap(string resourceName)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName))
            {
                if (s == null) return null;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = s;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
        }

        internal static ImageSource FromDrawingIcon(System.Drawing.Icon icon)
        {
            if (icon == null) return null;
            using (icon)
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
        }

        private static BitmapImage _appIcon;
        internal static BitmapImage AppIcon
        {
            get { return _appIcon ?? (_appIcon = LoadResourceBitmap("VTool.AppIcon.png")); }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CreateIconFromResourceEx(byte[] pbIconBits, uint cbIconBits, bool fIcon, uint dwVersion, int cxDesired, int cyDesired, uint uFlags);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private const int WM_SETICON = 0x0080;
        private const int SM_CXICON = 11;
        private const int SM_CXSMICON = 49;

        internal static int SmallIconSize { get { return Math.Max(16, GetSystemMetrics(SM_CXSMICON)); } }
        internal static int BigIconSize { get { return Math.Max(32, GetSystemMetrics(SM_CXICON)); } }

        private static readonly System.Collections.Generic.Dictionary<int, System.Drawing.Icon> _winIcons =
            new System.Collections.Generic.Dictionary<int, System.Drawing.Icon>();

        private static System.Drawing.Icon GetCachedWindowIcon(bool active, int size)
        {
            int key = (active ? 10000 : 0) + size;
            System.Drawing.Icon icon;
            if (!_winIcons.TryGetValue(key, out icon))
            {
                icon = CreateAppTrayIcon(active, size);
                _winIcons[key] = icon;
            }
            return icon;
        }

        // Applies crisp DPI-exact native PNG-backed HICONs for title bar (ICON_SMALL) and taskbar (ICON_BIG).
        internal static void ApplyWindowIcon(Window win, bool active = true)
        {
            if (win == null) return;
            IntPtr hwnd = new WindowInteropHelper(win).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int smallSz = SmallIconSize;
                int bigSz = BigIconSize;
                try
                {
                    uint dpi = GetDpiForWindow(hwnd);
                    if (dpi >= 96)
                    {
                        smallSz = Math.Max(16, (int)Math.Round(16.0 * dpi / 96.0));
                        bigSz = Math.Max(32, (int)Math.Round(32.0 * dpi / 96.0));
                    }
                }
                catch { }
                SendMessage(hwnd, WM_SETICON, IntPtr.Zero, GetCachedWindowIcon(active, smallSz).Handle);
                SendMessage(hwnd, WM_SETICON, new IntPtr(1), GetCachedWindowIcon(active, bigSz).Handle);
            }
            else
            {
                bool capturedActive = active;
                EventHandler handler = null;
                handler = (s, e) =>
                {
                    win.SourceInitialized -= handler;
                    ApplyWindowIcon(win, capturedActive);
                };
                win.SourceInitialized += handler;
            }
        }

        // Renders the embedded AppIcon.png as a crisp PNG-backed 32-bit ARGB System.Drawing.Icon for tray, titlebar & taskbar.
        internal static System.Drawing.Icon CreateAppTrayIcon(bool active, int size)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("VTool.AppIcon.png"))
            using (var src = new System.Drawing.Bitmap(s))
            using (var bmp = new System.Drawing.Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                using (var attrs = new System.Drawing.Imaging.ImageAttributes())
                {
                    g.Clear(System.Drawing.Color.Transparent);
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    g.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
                    attrs.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
                    if (!active)
                    {
                        var matrix = new System.Drawing.Imaging.ColorMatrix(new float[][]
                        {
                            new float[] { 0.35f, 0.35f, 0.35f, 0, 0 },
                            new float[] { 0.55f, 0.55f, 0.55f, 0, 0 },
                            new float[] { 0.10f, 0.10f, 0.10f, 0, 0 },
                            new float[] { 0,     0,     0,     1, 0 },
                            new float[] { 0.18f, 0.21f, 0.25f, 0, 1 }
                        });
                        attrs.SetColorMatrix(matrix);
                    }
                    g.DrawImage(src, new System.Drawing.Rectangle(0, 0, size, size), 0, 0, src.Width, src.Height, System.Drawing.GraphicsUnit.Pixel, attrs);
                }
                return ToIcon(bmp);
            }
        }

        // A square bitmap as an icon that keeps its soft (alpha) edges.
        internal static System.Drawing.Icon ToIcon(System.Drawing.Bitmap bmp)
        {
            IntPtr hIcon = IntPtr.Zero;
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                byte[] png = ms.ToArray();
                hIcon = CreateIconFromResourceEx(png, (uint)png.Length, true, 0x00030000, bmp.Width, bmp.Width, 0);
            }
            if (hIcon == IntPtr.Zero) hIcon = bmp.GetHicon();
            var icon = (System.Drawing.Icon)System.Drawing.Icon.FromHandle(hIcon).Clone();
            DestroyIcon(hIcon);
            return icon;
        }

        // Vector mouse icon that highlights either the left or right mouse button.
        internal static Viewbox MakeMouseButtonIcon(bool rightButton, double size = 15)
        {
            var canvas = new Canvas { Width = 16, Height = 18 };
            // Highlighted left or right half of the upper button region
            var fillPath = new System.Windows.Shapes.Path
            {
                Fill = Blue,
                Data = Geometry.Parse(rightButton
                    ? "M 8,1.5 L 9.5,1.5 C 12.3,1.5 14,3.2 14,6 L 14,8.5 L 8,8.5 Z"
                    : "M 8,1.5 L 6.5,1.5 C 3.7,1.5 2,3.2 2,6 L 2,8.5 L 8,8.5 Z")
            };
            canvas.Children.Add(fillPath);

            // Outer mouse body
            var body = new Rectangle
            {
                Width = 12,
                Height = 15,
                RadiusX = 5.5,
                RadiusY = 5.5,
                Stroke = Body,
                StrokeThickness = 1.25,
                Fill = Brushes.Transparent
            };
            Canvas.SetLeft(body, 2);
            Canvas.SetTop(body, 1.5);
            canvas.Children.Add(body);

            // Horizontal separator below buttons + vertical divider between left and right buttons
            canvas.Children.Add(new Line { X1 = 2.2, Y1 = 8.5, X2 = 13.8, Y2 = 8.5, Stroke = Body, StrokeThickness = 1.1 });
            canvas.Children.Add(new Line { X1 = 8, Y1 = 1.6, X2 = 8, Y2 = 8.5, Stroke = Body, StrokeThickness = 1.1 });

            return new Viewbox { Width = size, Height = size, Child = canvas, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        }

        // Lucian UX/UI Prompt #436 animated delete confirmation dialog (GPU 60-144fps).
        internal static bool ConfirmDelete(Window owner, string heading, string message, string confirmText = "Xóa", string cancelText = "Hủy")
        {
            var dlg = new DeleteConfirmDialog(owner, heading, message, confirmText, cancelText);
            return dlg.ShowDialog() == true;
        }

        // Unified WPF Fluent confirmation dialog (replaces native Win32 MessageBox).
        internal static bool Confirm(Window owner, string message, string title, bool danger = false, string yesText = "Có", string noText = "Không")
        {
            var dlg = CreateDialogWindow(owner, title, 400);
            var root = new StackPanel { Margin = new Thickness(18, 16, 18, 16) };
            root.Children.Add(MakeDialogBody(message, danger ? "\uE7BA" : "\uE9CE", danger ? AmberSoft : BlueSoft, danger ? Amber : Blue));

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            var noBtn = MakeButton(noText, null, "SecondaryButton", 34, 86);
            noBtn.IsCancel = true;
            noBtn.Margin = new Thickness(0, 0, 8, 0);
            var yesBtn = MakeButton(yesText, null, danger ? "DangerButton" : "PrimaryButton", 34, 86);
            yesBtn.IsDefault = !danger;
            yesBtn.Click += (s, e) => dlg.DialogResult = true;
            btns.Children.Add(noBtn);
            btns.Children.Add(yesBtn);
            root.Children.Add(btns);
            dlg.Content = root;
            return dlg.ShowDialog() == true;
        }

        // Unified WPF Fluent alert dialog (info / warning / error).
        internal static void Alert(Window owner, string message, string title, string kind = "info")
        {
            string glyph = kind == "error" ? "\uEA39" : kind == "warning" ? "\uE7BA" : Glyph.Info;
            SolidColorBrush bg = kind == "error" ? RedSoft : kind == "warning" ? AmberSoft : BlueSoft;
            SolidColorBrush fg = kind == "error" ? Red : kind == "warning" ? Amber : Blue;

            var dlg = CreateDialogWindow(owner, title, 420);
            var root = new StackPanel { Margin = new Thickness(18, 16, 18, 16) };
            var scroll = new ScrollViewer
            {
                MaxHeight = 380,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = MakeDialogBody(message, glyph, bg, fg)
            };
            root.Children.Add(scroll);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            var okBtn = MakeButton("Đóng", null, "PrimaryButton", 34, 86);
            okBtn.IsDefault = true;
            okBtn.IsCancel = true;
            btns.Children.Add(okBtn);
            root.Children.Add(btns);
            dlg.Content = root;
            dlg.ShowDialog();
        }

        // Shown when automatic update cannot overwrite or start the new exe, with a direct link to GitHub Releases.
        internal static void ShowManualUpdateDialog(Window owner, string version, string reason)
        {
            string message = "Không thể tự động cập nhật lên phiên bản " + version + ".\n\n"
                + "Lý do: " + reason + "\n\n"
                + "Vui lòng tải file " + Updates.ExeName + " mới từ GitHub và chép đè lên file hiện tại để cập nhật thủ công.";
            var dlg = CreateDialogWindow(owner, "Cập nhật thủ công " + Program.AppName, 450);
            dlg.Topmost = owner == null || !owner.IsVisible;
            var root = new StackPanel { Margin = new Thickness(18, 16, 18, 16) };
            var scroll = new ScrollViewer
            {
                MaxHeight = 360,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = MakeDialogBody(message, "\uE7BA", AmberSoft, Amber)
            };
            root.Children.Add(scroll);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            var closeBtn = MakeButton("Đóng", null, "SecondaryButton", 34, 86);
            closeBtn.IsCancel = true;
            closeBtn.Margin = new Thickness(0, 0, 8, 0);
            var openBtn = MakeButton("Mở trang tải về", Glyph.OpenNew, "PrimaryButton", 34);
            openBtn.IsDefault = true;
            openBtn.Click += (s, e) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Updates.ReleasesUrl) { UseShellExecute = true }); }
                catch { }
                dlg.Close();
            };
            btns.Children.Add(closeBtn);
            btns.Children.Add(openBtn);
            root.Children.Add(btns);
            dlg.Content = root;
            dlg.ShowDialog();
        }

        internal static Window CreateDialogWindow(Window owner, string title, double width)
        {
            var dlg = new Window
            {
                Title = title,
                Width = width,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Background = WindowBg,
                FontFamily = Sans,
                FontSize = 12.5,
                UseLayoutRounding = true
            };
            ApplyWindowIcon(dlg, true);
            if (owner != null && owner.IsVisible)
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return dlg;
        }

        private static Grid MakeDialogBody(string message, string glyph, SolidColorBrush bg, SolidColorBrush fg)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var tile = new Border
            {
                Width = 30,
                Height = 30,
                Background = Brushes.Transparent,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Child = Icon(glyph, 22, fg)
            };
            Grid.SetColumn(tile, 0);
            grid.Children.Add(tile);

            var tb = new TextBlock
            {
                Text = message,
                FontSize = 13,
                Foreground = Text,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(tb, 1);
            grid.Children.Add(tb);
            return grid;
        }
    }

    // Compact Fluent numeric input with inline Up/Down spinner buttons.
    internal sealed class FluentSpinner : Border
    {
        private readonly TextBox _box;
        private readonly RepeatButton _up, _down;
        private int _min = 1, _max = 1000000, _value = 1;
        private bool _updating;

        internal event Action ValueChanged;
        internal int Minimum { get { return _min; } set { _min = value; Clamp(); } }
        internal int Maximum { get { return _max; } set { _max = value; Clamp(); } }
        internal int Value
        {
            get { return _value; }
            set
            {
                int clamped = Math.Max(_min, Math.Min(_max, value));
                bool changed = clamped != _value;
                _value = clamped;
                _updating = true;
                _box.Text = _value.ToString(CultureInfo.InvariantCulture);
                _updating = false;
                if (changed && ValueChanged != null) ValueChanged();
            }
        }

        internal FluentSpinner(double width = 92, double height = 28)
        {
            Width = width;
            Height = height;
            Background = Ui.Surface;
            BorderBrush = Ui.Strong;
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(6);
            SnapsToDevicePixels = true;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });

            _box = new TextBox
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                FontFamily = Ui.Mono,
                FontSize = 12.5,
                Foreground = Ui.Text,
                TextAlignment = TextAlignment.Right,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 4, 0),
                Text = "1"
            };
            _box.GotKeyboardFocus += (s, e) => { BorderBrush = Ui.Blue; };
            _box.LostKeyboardFocus += (s, e) => { BorderBrush = Ui.Strong; CommitText(); };
            _box.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Up) { Value = _value + 1; e.Handled = true; }
                else if (e.Key == Key.Down) { Value = _value - 1; e.Handled = true; }
                else if (e.Key == Key.Enter) { CommitText(); }
            };
            _box.TextChanged += (s, e) =>
            {
                if (_updating) return;
                int v;
                if (int.TryParse(_box.Text.Trim(), out v) && v >= _min && v <= _max && v != _value)
                {
                    _value = v;
                    if (ValueChanged != null) ValueChanged();
                }
            };
            Grid.SetColumn(_box, 0);
            grid.Children.Add(_box);

            var spinGrid = new Grid();
            spinGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            spinGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            _up = MakeSpinButton("\uE70E", new CornerRadius(0, 5, 0, 0));
            _down = MakeSpinButton("\uE70D", new CornerRadius(0, 0, 5, 0));
            _up.Click += (s, e) => Value = _value + 1;
            _down.Click += (s, e) => Value = _value - 1;
            Grid.SetRow(_up, 0);
            Grid.SetRow(_down, 1);
            spinGrid.Children.Add(_up);
            spinGrid.Children.Add(_down);

            var spinBorder = new Border { BorderBrush = Ui.Divider, BorderThickness = new Thickness(1, 0, 0, 0), Child = spinGrid };
            Grid.SetColumn(spinBorder, 1);
            grid.Children.Add(spinBorder);

            MouseWheel += (s, e) =>
            {
                if (!IsEnabled) return;
                Value = _value + (e.Delta > 0 ? 1 : -1);
                e.Handled = true;
            };
            IsEnabledChanged += (s, e) =>
            {
                Background = IsEnabled ? Ui.Surface : Ui.Subtle;
                _box.Foreground = IsEnabled ? Ui.Text : Ui.Faint;
                Opacity = IsEnabled ? 1.0 : 0.72;
            };

            Child = grid;
        }

        internal static RepeatButton MakeSpinButton(string glyph, CornerRadius radius)
        {
            var btn = new RepeatButton
            {
                Delay = 350,
                Interval = 50,
                Focusable = false,
                Cursor = Cursors.Hand,
                Content = Ui.Icon(glyph, 7.5, Ui.Muted)
            };
            var tpl = new ControlTemplate(typeof(RepeatButton));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.Name = "Bd";
            bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            bd.SetValue(Border.CornerRadiusProperty, radius);
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            tpl.VisualTree = bd;
            var hov = new Trigger { Property = IsMouseOverProperty, Value = true };
            hov.Setters.Add(new Setter(Border.BackgroundProperty, Ui.Dyn("Divider"), "Bd"));
            tpl.Triggers.Add(hov);
            btn.Template = tpl;
            return btn;
        }

        private void CommitText()
        {
            int v;
            Value = int.TryParse(_box.Text.Trim(), out v) ? v : _value;
        }

        private void Clamp() { Value = _value; }
    }

    // Lucian UX/UI Prompt #436: Animated trash-can delete confirmation dialog in pure GPU-accelerated WPF.
    internal sealed class DeleteConfirmDialog : Window
    {
        private static readonly SolidColorBrush DangerRed = FreezeColor(217, 48, 74);
        private static readonly SolidColorBrush DangerRedHover = FreezeColor(194, 37, 62);
        private static readonly SolidColorBrush LightTint = FreezeColor(253, 236, 239);
        private static readonly SolidColorBrush LightInk = FreezeColor(22, 21, 27);
        private static readonly SolidColorBrush LightMuted = FreezeColor(87, 83, 95);
        private static readonly SolidColorBrush LightLine = FreezeColor(216, 214, 222);
        // The dialog lives a few seconds, so it takes the theme once, as it opens.
        private static SolidColorBrush Pick(SolidColorBrush light, SolidColorBrush tone) { return Ui.Dark ? FreezeColor(tone.Color.R, tone.Color.G, tone.Color.B) : light; }
        private static SolidColorBrush DangerTint { get { return Pick(LightTint, Ui.RedSoft); } }
        private static SolidColorBrush InkDark { get { return Pick(LightInk, Ui.Text); } }
        private static SolidColorBrush InkMuted { get { return Pick(LightMuted, Ui.Muted); } }
        private static SolidColorBrush LineBorder { get { return Pick(LightLine, Ui.Strong); } }
        private static SolidColorBrush CardFill { get { return Pick((SolidColorBrush)Brushes.White, Ui.Surface); } }

        private readonly Border _card;
        private readonly TranslateTransform _cardY = new TranslateTransform(0, 14);
        private readonly ScaleTransform _cardScale = new ScaleTransform(0.92, 0.92);
        private readonly Border _iconTile;
        private readonly TranslateTransform _tileY = new TranslateTransform(0, 0);
        private readonly RotateTransform _lidRot = new RotateTransform(0, 6, 9.5);
        private readonly TranslateTransform _docY = new TranslateTransform(0, -14);
        private readonly RotateTransform _docRot = new RotateTransform(-8, 16, 4);
        private readonly Canvas _docGroup;
        private readonly ScaleTransform _bodyScale = new ScaleTransform(1, 1, 16, 27);
        private readonly Button _cancelBtn, _deleteBtn;
        private bool _busy;

        private static SolidColorBrush FreezeColor(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        internal DeleteConfirmDialog(Window owner, string heading, string message, string confirmText, string cancelText)
        {
            Title = heading;
            Icon = Ui.AppIcon;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            UseLayoutRounding = true;
            FontFamily = Ui.Sans;

            if (owner != null && owner.IsVisible)
            {
                Owner = owner;
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else WindowStartupLocation = WindowStartupLocation.CenterScreen;

            // Animated SVG trash icon (exact geometry from Lucian #436, viewBox 0 0 32 32).
            var svgCanvas = new Canvas { Width = 32, Height = 32, ClipToBounds = false };

            // Clipped document dropping into bin
            var docClipHost = new Canvas { Width = 32, Height = 32, Clip = new RectangleGeometry(new Rect(-10, -30, 52, 40.5)) };
            _docGroup = new Canvas { Width = 32, Height = 32, Opacity = 0 };
            var docTransform = new TransformGroup();
            docTransform.Children.Add(_docRot);
            docTransform.Children.Add(_docY);
            _docGroup.RenderTransform = docTransform;
            _docGroup.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M12.5,-1.5 H17.5 L20.5,1.5 V9.5 H12.5 Z"),
                Fill = CardFill,
                Stroke = DangerRed,
                StrokeThickness = 1.5,
                StrokeLineJoin = PenLineJoin.Round
            });
            _docGroup.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M14.5,3.5 H18 M14.5,6 H18"),
                Stroke = DangerRed,
                StrokeThickness = 1.2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            });
            docClipHost.Children.Add(_docGroup);
            svgCanvas.Children.Add(docClipHost);

            // Lid pivoting at (6, 9.5)
            var lidGroup = new Canvas { Width = 32, Height = 32, RenderTransform = _lidRot };
            lidGroup.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M5.5,9.5 H26.5 M12.5,9 V7 A1.5,1.5 0 0 1 14,5.5 H18 A1.5,1.5 0 0 1 19.5,7 V9"),
                Stroke = DangerRed,
                StrokeThickness = 1.9,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            });
            svgCanvas.Children.Add(lidGroup);

            // Bin body scaling around (16, 27)
            var bodyGroup = new Canvas { Width = 32, Height = 32, RenderTransform = _bodyScale };
            bodyGroup.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M8,10.5 L9.3,25.1 A2.4,2.4 0 0 0 11.7,27.3 H20.3 A2.4,2.4 0 0 0 22.7,25.1 L24,10.5 M13.5,15 V22.5 M18.5,15 V22.5"),
                Stroke = DangerRed,
                StrokeThickness = 1.9,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            });
            svgCanvas.Children.Add(bodyGroup);

            var viewbox = new Viewbox { Width = 36, Height = 36, Child = svgCanvas, Stretch = Stretch.Uniform };
            _iconTile = new Border
            {
                Width = 60,
                Height = 60,
                CornerRadius = new CornerRadius(18),
                Background = DangerTint,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 16),
                RenderTransform = _tileY,
                Child = viewbox
            };

            var titleTb = new TextBlock
            {
                Text = heading,
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = InkDark
            };
            var descTb = new TextBlock
            {
                Text = message,
                FontSize = 13,
                LineHeight = 20,
                Foreground = InkMuted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 20)
            };

            _cancelBtn = MakeActionButton(cancelText, false);
            _deleteBtn = MakeActionButton(confirmText, true);
            _cancelBtn.Click += (s, e) => CloseWithFade(false);
            _deleteBtn.Click += (s, e) => PlayDeleteAndClose();

            var btnGrid = new Grid();
            btnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            btnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(_cancelBtn, 0);
            Grid.SetColumn(_deleteBtn, 2);
            btnGrid.Children.Add(_cancelBtn);
            btnGrid.Children.Add(_deleteBtn);

            var content = new StackPanel();
            content.Children.Add(_iconTile);
            content.Children.Add(titleTb);
            content.Children.Add(descTb);
            content.Children.Add(btnGrid);

            var cardGroup = new TransformGroup();
            cardGroup.Children.Add(_cardScale);
            cardGroup.Children.Add(_cardY);

            _card = new Border
            {
                Width = 312,
                Background = CardFill,
                BorderBrush = LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(20),
                Padding = new Thickness(22, 22, 22, 20),
                Margin = new Thickness(26, 22, 26, 30),
                Opacity = 0,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = cardGroup,
                Effect = new DropShadowEffect
                {
                    Color = Color.FromRgb(40, 30, 80),
                    Opacity = 0.22,
                    BlurRadius = 28,
                    ShadowDepth = 10,
                    Direction = 270
                },
                Child = content
            };

            Content = _card;

            Loaded += (s, e) => PlayEntrance();
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape && !_busy) { e.Handled = true; CloseWithFade(false); }
            };
        }

        private static Button MakeActionButton(string text, bool isDanger)
        {
            var btn = new Button
            {
                Content = text,
                Height = 42,
                FontFamily = Ui.Sans,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = isDanger ? Brushes.White : InkDark,
                Cursor = Cursors.Hand,
                RenderTransformOrigin = new Point(0.5, 0.5),
                FocusVisualStyle = (Style)Ui.Resources["FocusRing"]
            };

            var tpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.Name = "Bd";
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
            bd.SetValue(Border.BackgroundProperty, isDanger ? DangerRed : Brushes.Transparent);
            bd.SetValue(Border.BorderBrushProperty, isDanger ? Brushes.Transparent : LineBorder);
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(isDanger ? 0 : 1));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            tpl.VisualTree = bd;

            var hov = new Trigger { Property = IsMouseOverProperty, Value = true };
            hov.Setters.Add(new Setter(Border.BackgroundProperty, isDanger ? (object)DangerRedHover : Ui.Dyn("Subtle"), "Bd"));
            var press = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
            press.Setters.Add(new Setter(RenderTransformProperty, new ScaleTransform(0.95, 0.95)));
            tpl.Triggers.Add(hov);
            tpl.Triggers.Add(press);
            btn.Template = tpl;
            return btn;
        }

        private void PlayEntrance()
        {
            var spring = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.32 };
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(Ui.Motion ? 360 : 0);
            _cardY.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, dur) { EasingFunction = spring });
            _cardScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, 1.0, dur) { EasingFunction = spring });
            _cardScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.92, 1.0, dur) { EasingFunction = spring });
            _card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Ui.Motion ? 220 : 0)) { EasingFunction = ease });
            _cancelBtn.Focus();
        }

        private void PlayDeleteAndClose()
        {
            if (_busy) return;
            _busy = true;
            _cancelBtn.IsHitTestVisible = false;
            _deleteBtn.IsHitTestVisible = false;
            if (!Ui.Motion) { CloseWithFade(true, true); return; }
            _cancelBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(0.42, TimeSpan.FromMilliseconds(180)));

            // 1. Lid opens (-38 deg), holds while document drops, snaps shut (+7 deg), settles (0 deg).
            var lid = new DoubleAnimationUsingKeyFrames();
            lid.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(0))));
            lid.KeyFrames.Add(new SplineDoubleKeyFrame(-38, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(240)), new KeySpline(0.3, 1.0, 0.5, 1.0)));
            lid.KeyFrames.Add(new LinearDoubleKeyFrame(-38, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(620))));
            lid.KeyFrames.Add(new SplineDoubleKeyFrame(7, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(790)), new KeySpline(0.3, 0.0, 0.5, 1.0)));
            lid.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(950)), new KeySpline(0.2, 0.8, 0.2, 1.0)));
            _lidRot.BeginAnimation(RotateTransform.AngleProperty, lid);

            // 2. Document appears and drops into the open bin.
            var docOp = new DoubleAnimationUsingKeyFrames();
            docOp.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(0))));
            docOp.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140))));
            docOp.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260))));
            docOp.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(700))));
            _docGroup.BeginAnimation(OpacityProperty, docOp);

            var docMove = new DoubleAnimationUsingKeyFrames();
            docMove.KeyFrames.Add(new DiscreteDoubleKeyFrame(-14, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(0))));
            docMove.KeyFrames.Add(new LinearDoubleKeyFrame(-12, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260))));
            docMove.KeyFrames.Add(new SplineDoubleKeyFrame(14, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(630)), new KeySpline(0.5, 0.0, 0.6, 1.0)));
            _docY.BeginAnimation(TranslateTransform.YProperty, docMove);

            var docSpin = new DoubleAnimationUsingKeyFrames();
            docSpin.KeyFrames.Add(new DiscreteDoubleKeyFrame(-8, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(0))));
            docSpin.KeyFrames.Add(new LinearDoubleKeyFrame(-4, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260))));
            docSpin.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(560))));
            _docRot.BeginAnimation(RotateTransform.AngleProperty, docSpin);

            // 3. Bin body squash & rebound when lid snaps shut.
            var sx = new DoubleAnimationUsingKeyFrames();
            sx.KeyFrames.Add(new DiscreteDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(760))));
            sx.KeyFrames.Add(new LinearDoubleKeyFrame(1.07, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(850))));
            sx.KeyFrames.Add(new LinearDoubleKeyFrame(0.97, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(950))));
            sx.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1060))));
            _bodyScale.BeginAnimation(ScaleTransform.ScaleXProperty, sx);

            var sy = new DoubleAnimationUsingKeyFrames();
            sy.KeyFrames.Add(new DiscreteDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(760))));
            sy.KeyFrames.Add(new LinearDoubleKeyFrame(0.90, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(850))));
            sy.KeyFrames.Add(new LinearDoubleKeyFrame(1.04, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(950))));
            sy.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1060))));
            _bodyScale.BeginAnimation(ScaleTransform.ScaleYProperty, sy);

            // 4. Icon tile gentle impact bounce.
            var tile = new DoubleAnimationUsingKeyFrames();
            tile.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(780))));
            tile.KeyFrames.Add(new LinearDoubleKeyFrame(2, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(850))));
            tile.KeyFrames.Add(new LinearDoubleKeyFrame(-1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(950))));
            tile.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1060))));
            tile.Completed += (s, e) => CloseWithFade(true, true);
            _tileY.BeginAnimation(TranslateTransform.YProperty, tile);
        }

        private void CloseWithFade(bool result, bool fromDelete = false)
        {
            if (_busy && !fromDelete) return;
            _busy = true;
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var dur = TimeSpan.FromMilliseconds(Ui.Motion ? 200 : 0);
            var fade = new DoubleAnimation(0, dur) { EasingFunction = ease };
            fade.Completed += (s, e) => { DialogResult = result; };
            _cardY.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, dur) { EasingFunction = ease });
            _cardScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.93, dur) { EasingFunction = ease });
            _cardScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.93, dur) { EasingFunction = ease });
            _card.BeginAnimation(OpacityProperty, fade);
        }
    }

    internal sealed class FluentToggle : CheckBox
    {
        private static readonly Color OnColor = Color.FromRgb(22, 163, 74);
        private static Color OffColor { get { return Ui.ToggleOff.Color; } }
        private Border _track;
        private TranslateTransform _knobX;

        internal FluentToggle()
        {
            Style = (Style)Ui.Resources["ToggleSwitch"];
            Ui.ThemeChanged += () => UpdateVisual(false);
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            _track = GetTemplateChild("PART_Track") as Border;
            var knob = GetTemplateChild("PART_Knob") as FrameworkElement;
            _knobX = knob != null ? knob.RenderTransform as TranslateTransform : null;
            UpdateVisual(false);
        }

        protected override void OnChecked(RoutedEventArgs e) { base.OnChecked(e); UpdateVisual(IsLoaded && Ui.Motion); }
        protected override void OnUnchecked(RoutedEventArgs e) { base.OnUnchecked(e); UpdateVisual(IsLoaded && Ui.Motion); }

        private void UpdateVisual(bool animate)
        {
            if (_track == null || _knobX == null) return;
            bool on = IsChecked == true;
            double targetX = on ? 18.0 : 0.0;
            Color targetColor = on ? OnColor : OffColor;
            var bg = _track.Background as SolidColorBrush;
            var bd = _track.BorderBrush as SolidColorBrush;
            if (bg == null || bg.IsFrozen) { bg = new SolidColorBrush(targetColor); _track.Background = bg; }
            if (bd == null || bd.IsFrozen) { bd = new SolidColorBrush(targetColor); _track.BorderBrush = bd; }

            if (animate)
            {
                var dur = TimeSpan.FromMilliseconds(170);
                var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
                _knobX.BeginAnimation(TranslateTransform.XProperty, new System.Windows.Media.Animation.DoubleAnimation(targetX, dur) { EasingFunction = ease });
                bg.BeginAnimation(SolidColorBrush.ColorProperty, new System.Windows.Media.Animation.ColorAnimation(targetColor, dur));
                bd.BeginAnimation(SolidColorBrush.ColorProperty, new System.Windows.Media.Animation.ColorAnimation(targetColor, dur));
            }
            else
            {
                _knobX.BeginAnimation(TranslateTransform.XProperty, null);
                _knobX.X = targetX;
                bg.BeginAnimation(SolidColorBrush.ColorProperty, null);
                bg.Color = targetColor;
                bd.BeginAnimation(SolidColorBrush.ColorProperty, null);
                bd.Color = targetColor;
            }
        }
    }
}
