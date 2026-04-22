default:
    @just --list

build:
    dotnet build Oomfi.slnx -v m -nologo

run *args:
    dotnet run --project src/Oomfi.App -c Release -v q -nologo -- {{args}}

dev:
    dotnet run --project ../vibekit/src/Vibekit.DevHost -- --project src/Oomfi.App

fmt:
    dotnet format Oomfi.slnx --verbosity diag

clean:
    dotnet clean -v q -nologo
    fd -t d -I '^(bin|obj)$' | xargs -r rm -rf
