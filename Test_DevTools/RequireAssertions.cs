// The calls to UnityEngine.Assertions.Assert are compiled out of an assembly that doesn't define
// UNITY_ASSERTIONS, and the tests then pass without checking anything.
#if !UNITY_ASSERTIONS
#error Define UNITY_ASSERTIONS in the project that compiles DevTools' tests.
#endif
