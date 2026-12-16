import Lake
open Lake DSL

package «saas-spec» where
  moreLeanArgs := #["-DwarningAsError=true"]

@[default_target]
lean_lib Saas

@[default_target]
lean_exe conformance where
  root := `Main
