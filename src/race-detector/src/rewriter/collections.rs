//! The ordinary collections of .NET, which two threads can't use without a lock if one of them changes the content.
//!
//! Their fields are not checked. Each of their methods says instead whether it reads or changes the whole collection, so
//! that the report is about the method that the program called.

/// What a method does with the collection.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Usage {
    Create,
    Read,
    Write,
}

/// Where the collection comes from.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Owner {
    /// The first argument, which is `this` in most of the methods
    FirstArgument,
    /// A member of `this`, which is an enumerator or another view of the collection
    Member,
}

const COLLECTIONS: &[&str] = &[
    "System.Collections.ArrayList",
    "System.Collections.BitArray",
    "System.Collections.Generic.Dictionary`2",
    "System.Collections.Generic.HashSet`1",
    "System.Collections.Generic.LinkedList`1",
    "System.Collections.Generic.List`1",
    "System.Collections.Generic.OrderedDictionary`2",
    "System.Collections.Generic.PriorityQueue`2",
    "System.Collections.Generic.Queue`1",
    "System.Collections.Generic.SortedDictionary`2",
    "System.Collections.Generic.SortedList`2",
    "System.Collections.Generic.SortedSet`1",
    "System.Collections.Generic.Stack`1",
    "System.Collections.ObjectModel.Collection`1",
    "System.Collections.Queue",
    "System.Collections.SortedList",
    "System.Collections.Stack",
    "System.Text.StringBuilder",
];

/// The static methods of these types receive a collection.
const HELPERS: &[&str] = &[
    "System.Collections.Generic.CollectionExtensions",
    "System.Runtime.InteropServices.CollectionsMarshal",
];

/// The interfaces that give access to the content of a collection.
const INTERFACES: &[&str] = &[
    "System.Collections.Generic.ICollection`1",
    "System.Collections.Generic.IDictionary`2",
    "System.Collections.Generic.IList`1",
    "System.Collections.Generic.IReadOnlyCollection`1",
    "System.Collections.Generic.IReadOnlyDictionary`2",
    "System.Collections.Generic.IReadOnlyList`1",
    "System.Collections.Generic.IReadOnlySet`1",
    "System.Collections.Generic.ISet`1",
    "System.Collections.ICollection",
    "System.Collections.IDictionary",
    "System.Collections.IList",
];

/// The types inside a generic collection that only give another access to it.
const VIEWS: &[&str] = &[
    "AlternateLookup`1",
    "Enumerator",
    "KeyCollection",
    "KeyList",
    "SortedListKeyEnumerator",
    "SortedListValueEnumerator",
    "UnorderedItemsCollection",
    "ValueCollection",
    "ValueList",
];

/// How the views name their collection.
const OWNERS: &[&str] = &[
    "_dict",
    "_dictionary",
    "_hashSet",
    "_list",
    "_queue",
    "_sortedList",
    "_stack",
    "_tree",
    "get_Dictionary",
    "get_Set",
];

const WRITES: &[&str] = &[
    "Add",
    "AddAfter",
    "AddBefore",
    "AddFirst",
    "AddLast",
    "AddRange",
    "And",
    "Append",
    "AppendFormat",
    "AppendJoin",
    "AppendLine",
    "Clear",
    "Dequeue",
    "DequeueEnqueue",
    "Enqueue",
    "EnqueueDequeue",
    "EnqueueRange",
    "EnsureCapacity",
    "ExceptWith",
    "GetValueRefOrAddDefault",
    "Insert",
    "InsertRange",
    "IntersectWith",
    "LeftShift",
    "Not",
    "Or",
    "Pop",
    "Push",
    "Remove",
    "RemoveAll",
    "RemoveAt",
    "RemoveFirst",
    "RemoveLast",
    "RemoveRange",
    "RemoveWhere",
    "Replace",
    "Reverse",
    "RightShift",
    "Set",
    "SetAll",
    "SetAt",
    "SetByIndex",
    "SetCount",
    "SetRange",
    "SetValueAtIndex",
    "Sort",
    "SymmetricExceptWith",
    "TrimExcess",
    "TrimToSize",
    "TryAdd",
    "TryDequeue",
    "TryPop",
    "UnionWith",
    "Xor",
];

/// These methods don't use the content, or only use the view.
const IGNORED: &[&str] = &[
    "AsReadOnly",
    "Dispose",
    "GetAlternateLookup",
    "GetObjectData",
    "OnDeserialization",
    "Reset",
    "TryGetAlternateLookup",
    "get_Comparer",
    "get_Current",
    "get_Dictionary",
    "get_Entry",
    "get_IsFixedSize",
    "get_IsReadOnly",
    "get_IsSynchronized",
    "get_Key",
    "get_Keys",
    "get_MaxCapacity",
    "get_Set",
    "get_SyncRoot",
    "get_UnorderedItems",
    "get_Value",
    "get_Values",
];

/// Whether a call to this type proves that the program uses the collection.
pub(crate) fn is_used_through(type_name: &str) -> bool {
    COLLECTIONS.contains(&type_name)
        || HELPERS.contains(&type_name)
        || INTERFACES.contains(&type_name)
        || is_view(type_name)
}

/// Whether this type is a collection, and not another access to one.
pub(crate) fn is_collection(type_name: &str) -> bool {
    COLLECTIONS.contains(&type_name)
}

/// Whether the member of a view is its collection.
pub(crate) fn is_owner(member: &str) -> bool {
    OWNERS.contains(&member)
}

/// Whether the methods of this type of .NET say what they do with the collection.
pub(crate) fn is_known(type_name: &str) -> bool {
    COLLECTIONS.contains(&type_name) || HELPERS.contains(&type_name) || is_view(type_name)
}

fn is_view(type_name: &str) -> bool {
    let mut names = type_name.split('+');
    names.next().is_some_and(|collection| {
        collection.starts_with("System.Collections.Generic.") && COLLECTIONS.contains(&collection)
    }) && names.next().is_some_and(|view| VIEWS.contains(&view))
        && names.all(|view| VIEWS.contains(&view))
}

/// What a method does with a collection, from the attributes that it has in the metadata.
pub(crate) fn find(type_name: &str, name: &str, attributes: u32) -> Option<(Usage, Owner)> {
    const ACCESS_MASK: u32 = 0x7;
    const PUBLIC: u32 = 0x6;
    const STATIC: u32 = 0x10;

    let is_static = attributes & STATIC != 0;
    let owner = if HELPERS.contains(&type_name) {
        is_static.then_some(Owner::FirstArgument)?
    } else if is_static {
        return None;
    } else if COLLECTIONS.contains(&type_name) {
        Owner::FirstArgument
    } else if is_view(type_name) {
        Owner::Member
    } else {
        return None;
    };
    if name == ".ctor" {
        return (owner == Owner::FirstArgument).then_some((Usage::Create, owner));
    }

    // The explicit implementation of an interface is private, and its name contains the one of the interface
    let (interface, name) = name.rsplit_once('.').unwrap_or(("", name));
    // The reads of an alternate lookup share a private method, the only one that gets the collection
    let is_shared_read = owner == Owner::Member && name == "FindValue";
    let is_visible = attributes & ACCESS_MASK == PUBLIC || !interface.is_empty() || is_shared_read;
    if !is_visible || IGNORED.contains(&name) {
        return None;
    }

    // The one of `SortedSet<T>` gives an enumerable
    let is_enumerable = name == "Reverse" && type_name == "System.Collections.Generic.SortedSet`1";
    let usage = if (name.starts_with("set_") || WRITES.contains(&name)) && !is_enumerable {
        Usage::Write
    } else {
        Usage::Read
    };
    Some((usage, owner))
}

#[cfg(test)]
mod tests {
    use super::*;

    const PUBLIC: u32 = 0x6;
    const PRIVATE: u32 = 0x1;
    const PUBLIC_STATIC: u32 = 0x16;

    #[test]
    fn the_methods_read_or_change_their_collection() {
        let list = |name, attributes| {
            find("System.Collections.Generic.List`1", name, attributes).map(|found| found.0)
        };
        assert_eq!(list("Add", PUBLIC), Some(Usage::Write));
        assert_eq!(list("set_Item", PUBLIC), Some(Usage::Write));
        assert_eq!(list("get_Item", PUBLIC), Some(Usage::Read));
        assert_eq!(list(".ctor", PUBLIC), Some(Usage::Create));
        assert_eq!(list("get_IsReadOnly", PUBLIC), None);
        assert_eq!(list("AddWithResize", PRIVATE), None);
        assert_eq!(
            list("System.Collections.IList.Add", PRIVATE),
            Some(Usage::Write)
        );
        assert_eq!(
            list(
                "System.Collections.Generic.IEnumerable<T>.GetEnumerator",
                PRIVATE
            ),
            Some(Usage::Read)
        );
    }

    #[test]
    fn a_view_uses_its_collection() {
        for view in [
            "System.Collections.Generic.List`1+Enumerator",
            "System.Collections.Generic.Dictionary`2+KeyCollection+Enumerator",
        ] {
            assert_eq!(
                find(view, "MoveNext", PUBLIC),
                Some((Usage::Read, Owner::Member))
            );
            assert_eq!(find(view, ".ctor", PUBLIC), None);
        }
        assert_eq!(
            find("System.Collections.ArrayList+SyncArrayList", "Add", PUBLIC),
            None,
            "it takes a lock first"
        );
    }

    #[test]
    fn the_static_methods_of_the_helpers_receive_the_collection() {
        assert_eq!(
            find(
                "System.Runtime.InteropServices.CollectionsMarshal",
                "AsSpan",
                PUBLIC_STATIC
            ),
            Some((Usage::Read, Owner::FirstArgument))
        );
        assert_eq!(
            find(
                "System.Collections.Generic.HashSet`1",
                "CreateSetComparer",
                PUBLIC_STATIC
            ),
            None
        );
    }
}
