using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DockIsland
{
    sealed partial class IslandWindow
    {
        static readonly ResourceDictionary PreferenceStyles = BuildPreferenceStyles();

        static Border PreferencesCard(params UIElement[] elements)
        {
            var card = Card(elements);
            card.Background = Brushes.Black;
            card.BorderBrush = Paint("#303034");
            card.BorderThickness = new Thickness(1);
            return card;
        }

        void StylePreferencesTabs(bool settingsOpen)
        {
            var template = settingsOpen ? (ControlTemplate)PreferenceStyles["SettingsTab"] : ButtonSkin;
            foreach (var button in tabs.Children.OfType<Button>())
            {
                button.Template = template;
                button.Tag = settingsOpen && (string)button.Content == "Settings" ? "selected" : null;
            }
        }

        static ResourceDictionary BuildPreferenceStyles()
        {
            const string markup = @"
<ResourceDictionary xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                    xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">
  <SolidColorBrush x:Key=""PillFill"" Color=""#202024"" />
  <SolidColorBrush x:Key=""PillHover"" Color=""#2B2B30"" />
  <SolidColorBrush x:Key=""PillSelected"" Color=""#38383E"" />
  <SolidColorBrush x:Key=""PillFocus"" Color=""#ACACB3"" />
  <ControlTemplate x:Key=""SettingsTab"" TargetType=""Button"">
    <Border x:Name=""Frame"" Background=""{StaticResource PillFill}"" BorderBrush=""Transparent"" BorderThickness=""1""
            CornerRadius=""18"" Padding=""{TemplateBinding Padding}"">
      <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center"" />
    </Border>
    <ControlTemplate.Triggers>
      <Trigger Property=""IsMouseOver"" Value=""True"">
        <Setter TargetName=""Frame"" Property=""Background"" Value=""{StaticResource PillHover}"" />
      </Trigger>
      <Trigger Property=""Tag"" Value=""selected"">
        <Setter TargetName=""Frame"" Property=""Background"" Value=""{StaticResource PillSelected}"" />
      </Trigger>
      <Trigger Property=""IsKeyboardFocused"" Value=""True"">
        <Setter TargetName=""Frame"" Property=""BorderBrush"" Value=""{StaticResource PillFocus}"" />
      </Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>
  <Style x:Key=""SettingToggle"" TargetType=""CheckBox"">
    <Setter Property=""Cursor"" Value=""Hand"" />
    <Setter Property=""FocusVisualStyle"" Value=""{x:Null}"" />
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""CheckBox"">
          <Border x:Name=""Frame"" Background=""{StaticResource PillFill}"" CornerRadius=""18"" BorderBrush=""Transparent""
                  BorderThickness=""1"" Padding=""7,4"">
            <StackPanel Orientation=""Horizontal"">
              <Border Width=""13"" Height=""13"" BorderBrush=""#73737A"" BorderThickness=""1""
                      CornerRadius=""2"" Margin=""0,0,6,0"" VerticalAlignment=""Center"">
                <Path x:Name=""Check"" Data=""M 2,6 L 4.3,8.3 L 9,3.5"" Stroke=""White""
                      StrokeThickness=""1.3"" StrokeLineJoin=""Round"" Visibility=""Collapsed"" />
              </Border>
              <ContentPresenter VerticalAlignment=""Center"" />
            </StackPanel>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property=""IsMouseOver"" Value=""True"">
              <Setter TargetName=""Frame"" Property=""Background"" Value=""{StaticResource PillHover}"" />
            </Trigger>
            <Trigger Property=""IsChecked"" Value=""True"">
              <Setter TargetName=""Check"" Property=""Visibility"" Value=""Visible"" />
            </Trigger>
            <Trigger Property=""IsKeyboardFocused"" Value=""True"">
              <Setter TargetName=""Frame"" Property=""BorderBrush"" Value=""{StaticResource PillFocus}"" />
            </Trigger>
            <Trigger Property=""IsEnabled"" Value=""False"">
              <Setter TargetName=""Frame"" Property=""Opacity"" Value=""0.55"" />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key=""DisplayItem"" TargetType=""ComboBoxItem"">
    <Setter Property=""Foreground"" Value=""White"" />
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""ComboBoxItem"">
          <Border x:Name=""Frame"" Background=""Transparent"" CornerRadius=""9"" Padding=""8,5"">
            <ContentPresenter />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property=""IsHighlighted"" Value=""True"">
              <Setter TargetName=""Frame"" Property=""Background"" Value=""{StaticResource PillSelected}"" />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key=""DisplayPicker"" TargetType=""ComboBox"">
    <Setter Property=""Foreground"" Value=""White"" />
    <Setter Property=""FocusVisualStyle"" Value=""{x:Null}"" />
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""ComboBox"">
          <Grid>
            <ToggleButton x:Name=""Selector"" Focusable=""False"" Foreground=""White"" Content=""{TemplateBinding SelectionBoxItem}""
                          BorderBrush=""Transparent"" Background=""{StaticResource PillFill}""
                          IsChecked=""{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}"">
              <ToggleButton.Template>
                <ControlTemplate TargetType=""ToggleButton"">
                  <Border Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}""
                          BorderThickness=""1"" CornerRadius=""18"" Padding=""9,4"">
                    <DockPanel>
                      <Path DockPanel.Dock=""Right"" Data=""M 0,0 L 4,4 L 8,0"" Stroke=""White""
                            StrokeThickness=""1.2"" VerticalAlignment=""Center"" Margin=""6,0,0,0"" />
                      <ContentPresenter Content=""{TemplateBinding Content}"" />
                    </DockPanel>
                  </Border>
                </ControlTemplate>
              </ToggleButton.Template>
            </ToggleButton>
            <Popup x:Name=""PART_Popup"" Placement=""Bottom"" IsOpen=""{TemplateBinding IsDropDownOpen}""
                   AllowsTransparency=""True"">
              <Border Background=""{StaticResource PillFill}"" BorderBrush=""#38383E"" BorderThickness=""1"" CornerRadius=""12"" Padding=""3""
                      MinWidth=""{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}"">
                <ScrollViewer MaxHeight=""190""><ItemsPresenter /></ScrollViewer>
              </Border>
            </Popup>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property=""IsMouseOver"" Value=""True"">
              <Setter TargetName=""Selector"" Property=""Background"" Value=""{StaticResource PillHover}"" />
            </Trigger>
            <Trigger Property=""IsKeyboardFocusWithin"" Value=""True"">
              <Setter TargetName=""Selector"" Property=""BorderBrush"" Value=""{StaticResource PillFocus}"" />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";
            return (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(markup);
        }
    }
}
