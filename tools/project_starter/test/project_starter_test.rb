# frozen_string_literal: true

require "minitest/autorun"
require "rbconfig"
require "tmpdir"
require_relative "../lib/project_starter"
require_relative "../templates/pcb/scripts/pcb_common"

class ProjectStarterTest < Minitest::Test
  def test_creates_basic_project_without_git
    Dir.mktmpdir do |dir|
      target = File.join(dir, "demo-project")
      result = create_project(target, template: "basic")

      assert_equal target, result.target_path
      assert_includes result.files, "README.md"
      assert File.exist?(File.join(target, "README.md"))
      assert File.exist?(File.join(target, "src", ".gitkeep"))
      assert File.exist?(File.join(target, "test", ".gitkeep"))
    end
  end

  def test_dry_run_does_not_create_target
    Dir.mktmpdir do |dir|
      target = File.join(dir, "dry-run-project")
      result = create_project(target, template: "node", dry_run: true, git: true)

      refute File.exist?(target)
      assert_includes result.files, "package.json"
      assert_includes result.commands, "git init"
    end
  end

  def test_creates_pcb_project_files_without_gerber
    Dir.mktmpdir do |dir|
      target = File.join(dir, "pcb-project")
      result = create_project(target, template: "pcb")

      assert_includes result.files, "prepare.rb"
      assert_includes result.files, "scripts/post-makera.rb"
      assert_includes result.files, "scripts/create-flatcam-project.rb"
      assert_includes result.files, "open-flatcam.ps1"
      assert File.exist?(File.join(target, "prepare.rb"))
      assert File.exist?(File.join(target, "scripts", "gen.all.ps1"))
      assert File.directory?(File.join(target, "gerber"))
      assert File.directory?(File.join(target, "flatcam"))
      assert File.directory?(File.join(target, "cut"))
    end
  end

  def test_pcb_dry_run_with_flatcam_project_previews_command
    Dir.mktmpdir do |dir|
      zip = File.join(dir, "Gerber_demo.zip")
      File.write(zip, "")
      target = File.join(dir, "pcb-dry-run")
      result = create_project(target, template: "pcb", dry_run: true, gerber_zip: zip, flatcam_project: true)

      assert_includes result.commands, "ruby prepare.rb Gerber_demo.zip 100 70 y"
      assert_includes result.commands, "ruby scripts/create-flatcam-project.rb --timeout 300"
    end
  end

  def test_pcb_dry_run_with_gerber_previews_prepare
    Dir.mktmpdir do |dir|
      zip = File.join(dir, "Gerber_demo.zip")
      File.write(zip, "")
      target = File.join(dir, "pcb-dry-run")
      result = create_project(target, template: "pcb", dry_run: true, git: true, gerber_zip: zip)

      refute File.exist?(target)
      assert_includes result.files, "Gerber_demo.zip"
      assert_includes result.commands, "ruby prepare.rb Gerber_demo.zip 100 70 y"
      assert_includes result.commands, "git init"
    end
  end

  def test_pcb_common_measures_full_circle_arc_outline
    Dir.mktmpdir do |dir|
      outline = File.join(dir, "Gerber_BoardOutlineLayer.GKO")
      File.write(outline, <<~GERBER)
        %FSLAX45Y45*%
        %MOMM*%
        D10*
        G75*
        G01
        X3433318Y2794000D02*
        G03X3433318Y2794000I-1985518J0D01*
        M02*
      GERBER

      assert_equal [-537718, 3433318, 808482, 4779518], PcbCommon.board_bounds(outline)
    end
  end

  def test_mirror_gerber_mirrors_arc_offsets_and_direction
    Dir.mktmpdir do |dir|
      outline = File.join(dir, "outline.gko")
      input = File.join(dir, "bottom.gbl")
      output = File.join(dir, "bottom-mirrored.gbl")

      File.write(outline, <<~GERBER)
        %FSLAX45Y45*%
        %MOMM*%
        X0Y0D02*
        X2000Y0D01*
        X2000Y2000D01*
        X0Y2000D01*
        X0Y0D01*
        M02*
      GERBER
      File.write(input, <<~GERBER)
        %FSLAX45Y45*%
        %MOMM*%
        G75*
        G01X100Y300D02*
        G03X500Y700I100J200D01*
        G02X100Y300I-300J-200D01*
        M02*
      GERBER

      script = File.expand_path("../templates/pcb/scripts/mirror-gerber.rb", __dir__)
      assert system(RbConfig.ruby, script, outline, input, output, "y")

      mirrored = File.read(output)
      assert_includes mirrored, "G01X100Y1700D02*"
      assert_includes mirrored, "G02X500Y1300I100J-200D01*"
      assert_includes mirrored, "G03X100Y1700I-300J200D01*"
    end
  end

  def test_pcb_template_handles_optional_bottom_silkscreen
    template_root = File.expand_path("../templates/pcb", __dir__)
    prepare = File.read(File.join(template_root, "prepare.rb"))
    prepare_position = File.read(File.join(template_root, "scripts", "prepare-position.sh"))

    assert_includes prepare, "Gerber_BottomSilkscreenLayer.GBO"
    assert_includes prepare, "07-bottom-silkscreen-mirrored"
    assert_includes prepare_position, "Gerber_BottomSilkscreenLayer.GBO"
  end

  def test_refuses_existing_directory_without_force
    Dir.mktmpdir do |dir|
      target = File.join(dir, "existing")
      FileUtils.mkdir_p(target)

      error = assert_raises(ProjectStarter::Error) do
        create_project(target)
      end

      assert_match(/already exists/, error.message)
    end
  end

  def test_go_template_uses_module_name
    Dir.mktmpdir do |dir|
      target = File.join(dir, "my-service")
      create_project(target, template: "go", module_name: "example.com/me/my-service")

      assert_equal "module example.com/me/my-service\n\ngo 1.22\n", File.read(File.join(target, "go.mod"))
      assert File.exist?(File.join(target, "cmd", "my-service", "main.go"))
    end
  end
  def test_prepare_drill_translates_decimal_and_fixed_point
    Dir.mktmpdir do |dir|
      input = File.join(dir, "input.drl")
      output = File.join(dir, "output.drl")
      File.write(input, "M48\n;FILE_FORMAT=3:3\nMETRIC,TZ\n%\nX129.61Y-99.11\nX129610Y-99110\nX-0.125Y0.100\n")
      script = File.expand_path("../templates/pcb/scripts/prepare-drill.rb", __dir__)
      assert system(RbConfig.ruby, script, input, output, "-91", "129")
      lines = File.readlines(output, chomp: true)
      assert_includes lines, "X38.610Y29.890"
      assert_includes lines, "X038610Y029890"
      assert_includes lines, "X-91.125Y129.100"
    end
  end
  def test_mirror_drill_handles_decimal_and_fixed_point
    Dir.mktmpdir do |dir|
      outline = File.join(dir, "outline.gko")
      input = File.join(dir, "input.drl")
      output = File.join(dir, "output.drl")
      File.write(outline, "%FSLAX35Y35*%\nX0000000Y0000000D02*\nX1000000Y7000000D01*\n")
      File.write(input, "M48\n;FILE_FORMAT=3:3\nMETRIC,TZ\n%\nX38.610Y29.890\nX038610Y029890\nX1.0Y-0.125\n")
      script = File.expand_path("../templates/pcb/scripts/mirror-drill.rb", __dir__)
      assert system(RbConfig.ruby, script, outline, input, output)
      lines = File.readlines(output, chomp: true)
      assert_includes lines, "X38.610Y40.11000"
      assert_includes lines, "X038610Y040110"
      assert_includes lines, "X1.0Y70.12500"
    end
  end

  private

  def create_project(target, template: "basic", dry_run: false, module_name: nil, git: false, gerber_zip: nil, flatcam_project: false)
    ProjectStarter::Scaffold.new(
      target_path: target,
      project_name: File.basename(target),
      template: template,
      git: git,
      force: false,
      dry_run: dry_run,
      module_name: module_name,
      gerber_zip: gerber_zip,
      flatcam_project: flatcam_project
    ).create
  end
end

