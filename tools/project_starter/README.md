# project_starter

A small Ruby CLI for creating a fresh project folder with useful starter files.

For PCB projects created with a Gerber zip, the default flow unpacks/prepares the Gerbers, writes the FlatCAM load script, launches FlatCAM, and waits for `Project_*_start.FlatPrj` to be saved.

## Run From This Repo

```bash
ruby tools/project_starter/bin/project-starter ../my-next-project path/to/Gerber_export.zip
```

Or use the root wrapper from this repo:

```bash
ruby scripts/new-project.rb ../my-next-project path/to/Gerber_export.zip
```

## Templates

- `pcb`: Default. PCB workflow files, `gerber/`, `flatcam/`, `cut/`, optional Gerber unzip/prepare, and FlatCAM project creation.
- `basic`: README, notes, setup scripts, `src/`, and `test/`.
- `ruby`: Basic files plus Gemfile, Rakefile, library stub, and Minitest.
- `go`: Basic files plus `go.mod` and a `cmd/<name>/main.go`.
- `node`: Basic files plus `package.json`, `src/index.js`, and a node test.

## Examples

```bash
ruby scripts/new-project.rb ../light-proj ~/Downloads/Gerber_light-night_light-ring_2026-06-08.zip
ruby scripts/new-project.rb ../light-proj --gerber ~/Downloads/Gerber_light-night_light-ring_2026-06-08.zip --stock 100x70
ruby scripts/new-project.rb ../light-proj ~/Downloads/Gerber_light-night_light-ring_2026-06-08.zip --no-flatcam-project
ruby scripts/new-project.rb ../scratch --template basic
ruby scripts/new-project.rb ../my-gem --template ruby
ruby scripts/new-project.rb ../my-service --template go --module example.com/me/my-service
ruby scripts/new-project.rb ../my-node-app --template node --no-git
```

Build and install as a local gem:

```bash
cd tools/project_starter
gem build project_starter.gemspec
gem install project_starter-0.1.0.gem
project-starter ../my-next-project
```

