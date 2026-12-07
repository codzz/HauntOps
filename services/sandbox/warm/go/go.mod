// Go modules pre-downloaded into the sandbox image's offline module cache (/opt/gomod). The sandbox has no network, so
// a repository's tests can only use modules (at these exact versions) that are cached here. See docs/sandbox.md.
module hauntops.dev/sandbox/warm

go 1.22

require (
	github.com/google/go-cmp v0.7.0
	github.com/stretchr/testify v1.10.0
)
